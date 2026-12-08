namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// One origin server (<c>Origins[]</c>) in <c>sb.json</c>.
    /// </summary>
    public class ServerOrigin
    {
        /// <summary>
        /// Origin identifier. Never null.
        /// </summary>
        public string Identifier { get; set; } = "";

        /// <summary>
        /// Display name. Never null.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Origin type. Never null.
        /// </summary>
        public string Type { get; set; } = "Http";

        /// <summary>
        /// Host name or address. Never null.
        /// </summary>
        public string Hostname { get; set; } = "127.0.0.1";

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// TLS to the origin. Default false.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// Health check path. Never null.
        /// </summary>
        public string HealthCheckUrl { get; set; } = "/health";

        /// <summary>
        /// Health check interval in milliseconds.
        /// </summary>
        public int HealthCheckIntervalMs { get; set; } = 1000;

        /// <summary>
        /// Failed checks before the origin is marked down.
        /// </summary>
        public int UnhealthyThreshold { get; set; } = 2;

        /// <summary>
        /// Passed checks before the origin is marked up.
        /// </summary>
        public int HealthyThreshold { get; set; } = 2;

        /// <summary>
        /// Parallel requests to the origin before requests queue.
        /// </summary>
        public int MaxParallelRequests { get; set; } = 10;

        /// <summary>
        /// Queued requests at which the proxy answers 429.
        /// </summary>
        public int RateLimitRequestsThreshold { get; set; } = 30;
    }
}
