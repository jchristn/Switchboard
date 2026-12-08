namespace Test.Benchmark.Sut
{
    using System;
    using System.IO;

    /// <summary>
    /// How the stack under test is built: the topology size, the port block, the Switchboard build to run, and the
    /// settings the harness varies. Read from the command line by <see cref="FromArguments"/>, so every value lands in
    /// the report.
    /// </summary>
    public class StackOptions
    {
        #region Public-Members

        /// <summary>
        /// HTTP listeners. Default 4 (PepperX's rest, s3, ws, mcp).
        /// </summary>
        public int Listeners { get; set; } = 4;

        /// <summary>
        /// Stub origins per group. Default 2.
        /// </summary>
        public int OriginsPerGroup { get; set; } = 2;

        /// <summary>
        /// First port of the block. Default 26000: below the Linux (32768) and Windows and macOS (49152) ephemeral
        /// ranges, and away from the 15xxx, 18xxx, 25xxx, 28xxx, 35xxx, and 38xxx blocks of sibling suites.
        /// </summary>
        public int PortBase { get; set; } = 26000;

        /// <summary>
        /// Path of <c>Switchboard.Server.dll</c>. Never null.
        /// </summary>
        public string ServerAssembly { get; set; } = "";

        /// <summary>
        /// Request history on the server. Default true, the shipped default.
        /// </summary>
        public bool History { get; set; } = true;

        /// <summary>
        /// Traffic analytics on the server (<c>Analytics.Enable</c>). Default true, the shipped default.
        /// <c>--analytics false</c> is the reference arm of the analytics overhead budget (BENCHMARKING.md).
        /// </summary>
        public bool Analytics { get; set; } = true;

        /// <summary>
        /// Keep-alive on the gateway listeners (<c>IO.EnableKeepAlive</c>). Default true, the shipped default since v7
        /// (<c>--keepalive false</c> measures the v6 behavior, <c>Connection: close</c> on every response).
        /// </summary>
        public bool KeepAlive { get; set; } = true;

        /// <summary>
        /// Origin <c>MaxParallelRequests</c>. Default 1024, so per-origin limits stay out of the proxy measurement (shipped default 10).
        /// </summary>
        public int MaxParallelRequests { get; set; } = 1024;

        /// <summary>
        /// Origin <c>RateLimitRequestsThreshold</c>. Default 100000, so per-origin limits stay out of the proxy measurement (shipped default 30).
        /// </summary>
        public int RateLimitRequestsThreshold { get; set; } = 100000;

        /// <summary>
        /// Endpoint <c>MaxRetries</c> on the main routes. Default 1. The <c>/noretry/</c> routes always use 0.
        /// </summary>
        public int MaxRetries { get; set; } = 1;

        /// <summary>
        /// Seconds to wait for the server to become ready and for every origin to answer through it. Default 60.
        /// </summary>
        public int StartupTimeoutSeconds { get; set; } = 60;

        /// <summary>
        /// Plain TCP listeners (<c>resp</c>, <c>mcp-tcp</c>, ...). Default 2. 0 leaves TCP out of the topology entirely;
        /// above 0 the PROXY v2 listener and the listener with no endpoint are added. Maximum 8.
        /// </summary>
        public int TcpListeners { get; set; } = 2;

        /// <summary>
        /// TCP endpoint <c>DrainTimeoutMs</c>. Default 5000, so the drain scenario finishes in seconds (shipped default
        /// 30000).
        /// </summary>
        public int TcpDrainTimeoutMs { get; set; } = 5000;

        /// <summary>
        /// TCP listener <c>CaptureSni</c> (read the server name from a TLS ClientHello). Default true, the shipped default.
        /// </summary>
        public bool CaptureSni { get; set; } = true;

        /// <summary>
        /// Server <c>Logging.MinimumSeverity</c> (0 debug, 1 info, 2 warning, 3 error, 4 alert). Default 2, so an origin
        /// marked unhealthy or healthy again is in the log kept with a failed level's evidence; nothing is logged per
        /// request at that level. Minimum 0, maximum 7.
        /// </summary>
        public int ServerLogSeverity { get; set; } = 2;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the options from the command line.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <returns>Options. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
        public static StackOptions FromArguments(BenchmarkContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            BenchmarkArguments a = context.Arguments;
            string configuration = a.GetString("configuration", "Release") ?? "Release";
            string defaultServer = Path.Combine(context.RepoRoot, "src", "Switchboard.Server", "bin", configuration, "net10.0", "Switchboard.Server.dll");

            StackOptions options = new StackOptions();
            options.Listeners = a.GetInt("listeners", options.Listeners, 1, 16);
            options.OriginsPerGroup = a.GetInt("origins-per-group", options.OriginsPerGroup, 1, 8);
            options.PortBase = a.GetInt("port-base", options.PortBase, 1024, 65000);
            options.ServerAssembly = Path.GetFullPath(a.GetString("server", defaultServer) ?? defaultServer);
            a.Record("server", context.Relative(options.ServerAssembly));
            options.History = a.GetBool("history", options.History);
            options.Analytics = a.GetBool("analytics", options.Analytics);
            options.KeepAlive = a.GetBool("keepalive", options.KeepAlive);
            options.MaxParallelRequests = a.GetInt("max-parallel", options.MaxParallelRequests, 1, 1000000);
            options.RateLimitRequestsThreshold = a.GetInt("rate-limit-threshold", options.RateLimitRequestsThreshold, 1, Int32.MaxValue);
            options.MaxRetries = a.GetInt("max-retries", options.MaxRetries, 0, 10);
            options.StartupTimeoutSeconds = a.GetInt("startup-timeout", options.StartupTimeoutSeconds, 5, 600);
            options.TcpListeners = a.GetInt("tcp-listeners", options.TcpListeners, 0, 8);
            options.TcpDrainTimeoutMs = a.GetInt("tcp-drain-timeout", options.TcpDrainTimeoutMs, 0, 3600000);
            options.CaptureSni = a.GetBool("capture-sni", options.CaptureSni);
            options.ServerLogSeverity = a.GetInt("server-log-severity", options.ServerLogSeverity, 0, 7);
            return options;
        }

        #endregion
    }
}
