namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// <c>Logging</c> in <c>sb.json</c>. Console logging is off so the server's output does not cost time during load.
    /// </summary>
    public class ServerLoggingSection
    {
        /// <summary>
        /// Log directory, relative to the server's working directory. Never null.
        /// </summary>
        public string LogDirectory { get; set; } = "./logs/";

        /// <summary>
        /// Log file name. Never null.
        /// </summary>
        public string LogFilename { get; set; } = "switchboard.log";

        /// <summary>
        /// Console logging. Default false.
        /// </summary>
        public bool ConsoleLogging { get; set; } = false;

        /// <summary>
        /// Colors in console output. Default false.
        /// </summary>
        public bool EnableColors { get; set; } = false;

        /// <summary>
        /// Minimum severity (0 debug, 1 info, 2 warning, 3 error, 4 alert, up to 7). Default 4; the builder sets
        /// <c>--server-log-severity</c> (default 2).
        /// </summary>
        public int MinimumSeverity { get; set; } = 4;
    }
}
