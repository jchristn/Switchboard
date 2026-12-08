namespace Test.Benchmark.Client
{
    using System;
    using System.Net;
    using System.Net.Http;
    using Test.Benchmark.Topology;

    /// <summary>
    /// Route layout and HTTP client construction for talking to Switchboard and to the stubs directly. With
    /// <see cref="SwitchboardSettingsBuilder"/>, the only code that knows Switchboard's paths. Stateless; thread safe.
    /// </summary>
    public static class SwitchboardClient
    {
        #region Public-Members

        /// <summary>
        /// Readiness path answered on every Switchboard listener.
        /// </summary>
        public const string ReadyPath = "/_sb/ready";

        /// <summary>
        /// Prefix served on every listener by that listener's own group.
        /// </summary>
        public const string ApiPrefix = "api";

        /// <summary>
        /// Prefix served on every listener by that listener's group, with retries off.
        /// </summary>
        public const string NoRetryPrefix = "noretry";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the pooled HTTP client for a run. Created once per run and shared by every request. No proxy, no
        /// redirects, no cookies, no decompression.
        /// </summary>
        /// <param name="maxConnectionsPerServer">Connection limit per host and port. Minimum 1.</param>
        /// <param name="timeoutSeconds">Request timeout. Minimum 1.</param>
        /// <returns>Client. Never null.</returns>
        public static HttpClient CreateHttpClient(int maxConnectionsPerServer, int timeoutSeconds)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                MaxConnectionsPerServer = Math.Max(1, maxConnectionsPerServer),
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                UseProxy = false,
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None,
                ConnectTimeout = TimeSpan.FromSeconds(10)
            };
            HttpClient client = new HttpClient(handler, true);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds));
            client.DefaultRequestVersion = HttpVersion.Version11;
            client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            return client;
        }

        /// <summary>
        /// Describe the HTTP client settings for the report.
        /// </summary>
        /// <param name="maxConnectionsPerServer">Connection limit per host and port.</param>
        /// <param name="timeoutSeconds">Request timeout.</param>
        /// <returns>Description. Never null.</returns>
        public static string Describe(int maxConnectionsPerServer, int timeoutSeconds)
        {
            return "SocketsHttpHandler HTTP/1.1, MaxConnectionsPerServer " + maxConnectionsPerServer + ", timeout " + timeoutSeconds
                + " s, pooled lifetime 10 min, no proxy, no redirects, no decompression";
        }

        /// <summary>
        /// URL of a route on a Switchboard listener.
        /// </summary>
        /// <param name="listener">Listener.</param>
        /// <param name="prefix">First path segment (<see cref="ApiPrefix"/>, a group identifier, or <see cref="NoRetryPrefix"/>).</param>
        /// <param name="name">Remaining path.</param>
        /// <param name="query">Query string starting with <c>?</c>, or empty.</param>
        /// <returns>URL. Never null.</returns>
        public static string ListenerUrl(TopologyListener listener, string prefix, string name, string query)
        {
            return listener.BaseUrl + "/" + prefix + "/" + name + query;
        }

        /// <summary>
        /// URL of the same route sent straight to a stub origin (reference arm).
        /// </summary>
        /// <param name="origin">Stub origin.</param>
        /// <param name="prefix">First path segment.</param>
        /// <param name="name">Remaining path.</param>
        /// <param name="query">Query string starting with <c>?</c>, or empty.</param>
        /// <returns>URL. Never null.</returns>
        public static string DirectUrl(TopologyOrigin origin, string prefix, string name, string query)
        {
            return "http://127.0.0.1:" + origin.Port + "/" + prefix + "/" + name + query;
        }

        /// <summary>
        /// URL of an origin's drain or undrain route on the management API.
        /// </summary>
        /// <param name="topology">Topology (for the management port).</param>
        /// <param name="originId">Origin identifier.</param>
        /// <param name="drain">True for <c>drain</c>, false for <c>undrain</c>.</param>
        /// <returns>URL. Never null.</returns>
        public static string OriginDrainUrl(BenchTopology topology, string originId, bool drain)
        {
            return "http://127.0.0.1:" + topology.ManagementPort + "/_sb/v1.0/origins/" + Uri.EscapeDataString(originId) + (drain ? "/drain" : "/undrain");
        }

        /// <summary>
        /// URL of a management API route.
        /// </summary>
        /// <param name="topology">Topology (for the management port).</param>
        /// <param name="pathAndQuery">Path below <c>/_sb/v1.0/</c>, with any query string, for example <c>analytics/live</c>.</param>
        /// <returns>URL. Never null.</returns>
        public static string ManagementUrl(BenchTopology topology, string pathAndQuery)
        {
            return "http://127.0.0.1:" + topology.ManagementPort + "/_sb/v1.0/" + pathAndQuery;
        }

        /// <summary>
        /// Liveness URL of a listener (<c>/_sb/health</c>, answered by Switchboard itself).
        /// </summary>
        /// <param name="listener">Listener.</param>
        /// <returns>URL. Never null.</returns>
        public static string LivenessUrl(TopologyListener listener)
        {
            return listener.BaseUrl + LivenessPath;
        }

        /// <summary>
        /// Liveness path answered on every Switchboard listener.
        /// </summary>
        public const string LivenessPath = "/_sb/health";

        /// <summary>
        /// Readiness URL of a listener.
        /// </summary>
        /// <param name="listener">Listener.</param>
        /// <returns>URL. Never null.</returns>
        public static string ReadyUrl(TopologyListener listener)
        {
            return listener.BaseUrl + ReadyPath;
        }

        #endregion
    }
}
