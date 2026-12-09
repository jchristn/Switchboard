namespace SampleApplication
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Database;

    /// <summary>
    /// Sample application that runs the Switchboard daemon in-process (no Docker) as a reverse proxy
    /// and API gateway in front of three WatsonWebserver origin servers. Several routes are load
    /// balanced across different subsets of the origins so the routing and load-balancing behavior is
    /// observable from a simple HTTP client such as curl. The daemon is hosted the way an embedding
    /// application should host it: built without starting, callbacks assigned, then started, with no
    /// management API, no default administrator, and no settings file.
    /// </summary>
    public static class Program
    {
        #region Public-Members

        /// <summary>
        /// Default TCP port the Switchboard proxy listens on when no override is supplied.
        /// </summary>
        public static int DefaultProxyPort
        {
            get { return _DefaultProxyPort; }
        }

        #endregion

        #region Private-Members

        private static readonly int _DefaultProxyPort = 8000;
        private static readonly int _Node1Port = 9001;
        private static readonly int _Node2Port = 9002;
        private static readonly int _Node3Port = 9003;
        private static readonly string _SampleToken = "sample-token";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Entry point. Starts the three origins and the Switchboard daemon, waits for the origins to
        /// become healthy, then runs until Ctrl+C.
        /// </summary>
        /// <param name="args">Optional command-line arguments. The first argument, when present and a valid port, overrides the proxy port (default is <see cref="DefaultProxyPort"/>).</param>
        /// <returns>A task that completes when the application shuts down.</returns>
        public static async Task Main(string[] args)
        {
            int proxyPort = ResolveProxyPort(args);

            List<SampleOriginServer> origins = new List<SampleOriginServer>
            {
                new SampleOriginServer(1, _Node1Port),
                new SampleOriginServer(2, _Node2Port),
                new SampleOriginServer(3, _Node3Port)
            };

            SwitchboardDaemon? daemon = null;

            try
            {
                foreach (SampleOriginServer origin in origins) origin.Start();

                SwitchboardSettings settings = BuildSettings(proxyPort);

                // Build the daemon without starting it: the database is opened and the configuration
                // imported, but nothing listens yet. The sample keeps its configuration in code, so it
                // needs no default administrator and no settings file on disk.
                SwitchboardHostOptions options = new SwitchboardHostOptions
                {
                    AutoStart = false,
                    SeedDefaultAdmin = false,
                    SettingsFilePath = null
                };
                daemon = new SwitchboardDaemon(settings, options);

                // Every hook is assigned before StartAsync, so the first request already goes through it.
                daemon.Callbacks = BuildCallbacks();
                await daemon.StartAsync(CancellationToken.None).ConfigureAwait(false);

                await WaitForOriginsHealthyAsync(settings, TimeSpan.FromSeconds(15), CancellationToken.None).ConfigureAwait(false);

                PrintBanner(proxyPort);

                using (ManualResetEventSlim shutdown = new ManualResetEventSlim(false))
                {
                    Console.CancelKeyPress += (object? sender, ConsoleCancelEventArgs e) =>
                    {
                        e.Cancel = true;
                        shutdown.Set();
                    };

                    shutdown.Wait();
                }

                Console.WriteLine();
                Console.WriteLine("Shutting down...");
                await daemon.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                daemon?.Dispose();
                foreach (SampleOriginServer origin in origins) origin.Dispose();
            }
        }

        #endregion

        #region Private-Methods

        private static int ResolveProxyPort(string[] args)
        {
            if (args != null && args.Length > 0
                && Int32.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                && parsed >= 1 && parsed <= 65535)
            {
                return parsed;
            }

            return _DefaultProxyPort;
        }

        // The gateway's authentication hook: requests on routes in an endpoint's Authenticated group
        // are forwarded only when they carry "Authorization: Bearer sample-token".
        private static SwitchboardCallbacks BuildCallbacks()
        {
            SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
            callbacks.AuthenticateAndAuthorize = ctx =>
            {
                string? header = ctx.Request.Headers.Get("Authorization");
                bool valid = String.Equals(header, "Bearer " + _SampleToken, StringComparison.Ordinal);

                AuthContext result = new AuthContext();
                result.Authentication.Result = valid ? AuthenticationResultEnum.Success : AuthenticationResultEnum.InvalidCredentials;
                result.Authorization.Result = valid ? AuthorizationResultEnum.Success : AuthorizationResultEnum.Denied;
                return Task.FromResult(result);
            };
            return callbacks;
        }

        private static SwitchboardSettings BuildSettings(int proxyPort)
        {
            SwitchboardSettings settings = new SwitchboardSettings();

            settings.Listeners.Http.Add(new Switchboard.Core.Settings.HttpListenerSettings("default", "localhost", proxyPort));

            settings.Logging.ConsoleLogging = true;
            settings.Logging.EnableColors = true;
            settings.Logging.MinimumSeverity = 1;

            settings.Database.Type = DatabaseTypeEnum.Sqlite;
            settings.Database.Filename = "./sampleapplication.db";

            settings.Management.Enable = false;
            settings.RequestHistory.Enable = false;

            settings.Origins.Add(BuildOrigin("node1", "Node 1", _Node1Port));
            settings.Origins.Add(BuildOrigin("node2", "Node 2", _Node2Port));
            settings.Origins.Add(BuildOrigin("node3", "Node 3", _Node3Port));

            // GET / and POST /echo may be served by any node.
            Dictionary<string, List<string>> anyRoutes = new Dictionary<string, List<string>>
            {
                { "GET", new List<string> { "/" } },
                { "POST", new List<string> { "/echo" } }
            };
            settings.Endpoints.Add(BuildEndpoint("root-and-echo", "Root and echo (any node)", anyRoutes,
                new List<string> { "node1", "node2", "node3" }));

            // GET /route1 -> nodes 1 and 2.
            settings.Endpoints.Add(BuildEndpoint("route1", "Route 1 (nodes 1 and 2)",
                SingleGetRoute("/route1"), new List<string> { "node1", "node2" }));

            // GET /route2 -> nodes 2 and 3.
            settings.Endpoints.Add(BuildEndpoint("route2", "Route 2 (nodes 2 and 3)",
                SingleGetRoute("/route2"), new List<string> { "node2", "node3" }));

            // GET /route3 -> nodes 1 and 3.
            settings.Endpoints.Add(BuildEndpoint("route3", "Route 3 (nodes 1 and 3)",
                SingleGetRoute("/route3"), new List<string> { "node1", "node3" }));

            // GET /api/users/{id} -> URL rewrite demo, any node. The client calls the public,
            // versioned URL "/api/users/{id}", but Switchboard rewrites it to the origin's internal
            // URL "/internal/v2/users/{id}" before forwarding. The origin never sees the original URL;
            // it responds showing the URL it received (rewritten) alongside the reconstructed original.
            ApiEndpoint rewriteEndpoint = BuildEndpoint("users-rewrite", "Users (URL rewrite demo)",
                SingleGetRoute("/api/users/{id}"), new List<string> { "node1", "node2", "node3" });
            rewriteEndpoint.RewriteUrls = new Dictionary<string, Dictionary<string, string>>
            {
                { "GET", new Dictionary<string, string> { { "/api/users/{id}", "/internal/v2/users/{id}" } } }
            };
            settings.Endpoints.Add(rewriteEndpoint);

            // GET /files/{*path} -> catch-all demo, node 3 only. The {*path} segment matches /files
            // and everything below it (/files/a, /files/a/b/c.txt, ...), and the full path is forwarded
            // unchanged. A catch-all is only used when no other route matches, so it never shadows
            // the more specific routes above.
            settings.Endpoints.Add(BuildEndpoint("files-catchall", "Files (catch-all demo)",
                SingleGetRoute("/files/{*path}"), new List<string> { "node3" }));

            // GET /private -> authentication demo, any node. The route is in the endpoint's
            // Authenticated group, so the sample's AuthenticateAndAuthorize callback decides.
            ApiEndpoint privateEndpoint = BuildEndpoint("private", "Private (authentication callback demo)",
                new Dictionary<string, List<string>>(), new List<string> { "node1", "node2", "node3" });
            privateEndpoint.Authenticated = new ApiEndpointGroup
            {
                ParameterizedUrls = SingleGetRoute("/private")
            };
            settings.Endpoints.Add(privateEndpoint);

            return settings;
        }

        private static Dictionary<string, List<string>> SingleGetRoute(string url)
        {
            return new Dictionary<string, List<string>>
            {
                { "GET", new List<string> { url } }
            };
        }

        private static OriginServer BuildOrigin(string identifier, string name, int port)
        {
            OriginServer origin = new OriginServer();
            origin.Identifier = identifier;
            origin.Name = name;
            // Use the IPv4 loopback rather than "localhost". "localhost" resolves to IPv6 (::1) first,
            // and because the origins listen on IPv4 only, every proxied request would otherwise wait
            // out a failed IPv6 connect before falling back to IPv4 (~2s per request).
            origin.Hostname = "127.0.0.1";
            origin.Port = port;
            origin.Ssl = false;
            origin.HealthCheckUrl = "/";
            origin.HealthCheckIntervalMs = 2000;
            origin.HealthyThreshold = 1;
            origin.UnhealthyThreshold = 2;
            origin.MaxParallelRequests = 100;
            origin.RateLimitRequestsThreshold = 1000;
            return origin;
        }

        private static ApiEndpoint BuildEndpoint(
            string identifier,
            string name,
            Dictionary<string, List<string>> parameterizedUrls,
            List<string> originIdentifiers)
        {
            ApiEndpoint endpoint = new ApiEndpoint();
            endpoint.Identifier = identifier;
            endpoint.Name = name;
            endpoint.LoadBalancing = LoadBalancingMode.RoundRobin;
            endpoint.Unauthenticated = new ApiEndpointGroup
            {
                ParameterizedUrls = parameterizedUrls
            };
            endpoint.OriginServers = originIdentifiers;
            return endpoint;
        }

        private static async Task WaitForOriginsHealthyAsync(SwitchboardSettings settings, TimeSpan timeout, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout);

            while (settings.Origins.Any(o => !o.Healthy))
            {
                if (token.IsCancellationRequested) return;
                if (DateTime.UtcNow > deadline) return;
                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }

        private static void PrintBanner(int proxyPort)
        {
            string baseUrl = "http://localhost:" + proxyPort.ToString(CultureInfo.InvariantCulture);

            Console.WriteLine();
            Console.WriteLine("================================================================================");
            Console.WriteLine("  Switchboard Sample Application");
            Console.WriteLine("================================================================================");
            Console.WriteLine();
            Console.WriteLine("  Proxy listening at " + baseUrl);
            Console.WriteLine("  Origins: node 1 (:" + _Node1Port + "), node 2 (:" + _Node2Port + "), node 3 (:" + _Node3Port + ")");
            Console.WriteLine();
            Console.WriteLine("  Try these routes:");
            Console.WriteLine("    curl " + baseUrl + "/            # any node");
            Console.WriteLine("    curl " + baseUrl + "/route1      # node 1 or 2");
            Console.WriteLine("    curl " + baseUrl + "/route2      # node 2 or 3");
            Console.WriteLine("    curl " + baseUrl + "/route3      # node 1 or 3");
            Console.WriteLine("    curl -X POST -d 'hi' " + baseUrl + "/echo   # any node, echoes body");
            Console.WriteLine("    curl " + baseUrl + "/api/users/42   # URL rewrite: origin receives /internal/v2/users/42");
            Console.WriteLine("    curl " + baseUrl + "/files/docs/readme.md   # catch-all /files/{*path}: node 3, any depth");
            Console.WriteLine("    curl " + baseUrl + "/private     # 401: no token");
            Console.WriteLine("    curl -H 'Authorization: Bearer " + _SampleToken + "' " + baseUrl + "/private   # authenticated by the host's callback");
            Console.WriteLine();
            Console.WriteLine("  Repeat a request to see load balancing rotate between eligible nodes.");
            Console.WriteLine("  Press Ctrl+C to stop.");
            Console.WriteLine();
        }

        #endregion
    }
}
