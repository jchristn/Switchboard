namespace Test.Benchmark.Client.ServerSettings
{
    using System.Collections.Generic;

    /// <summary>
    /// The subset of Switchboard's <c>sb.json</c> the harness writes. Field names follow the shipped settings file
    /// (<c>Docker/sb.json</c>); anything not set here keeps Switchboard's default.
    /// </summary>
    public class ServerSettingsDocument
    {
        /// <summary>
        /// Logging. Never null.
        /// </summary>
        public ServerLoggingSection Logging { get; set; } = new ServerLoggingSection();

        /// <summary>
        /// Database. Never null.
        /// </summary>
        public ServerDatabaseSection Database { get; set; } = new ServerDatabaseSection();

        /// <summary>
        /// Management API listener. Never null.
        /// </summary>
        public ServerManagementSection Management { get; set; } = new ServerManagementSection();

        /// <summary>
        /// Request history. Never null.
        /// </summary>
        public ServerToggleSection RequestHistory { get; set; } = new ServerToggleSection();

        /// <summary>
        /// Traffic analytics. Never null.
        /// </summary>
        public ServerToggleSection Analytics { get; set; } = new ServerToggleSection();

        /// <summary>
        /// Telemetry. Never null.
        /// </summary>
        public ServerToggleSection Telemetry { get; set; } = new ServerToggleSection();

        /// <summary>
        /// Gateway listeners. Never null.
        /// </summary>
        public ServerListenersSection Listeners { get; set; } = new ServerListenersSection();

        /// <summary>
        /// HTTP endpoints. Never null.
        /// </summary>
        public List<ServerEndpoint> Endpoints { get; set; } = new List<ServerEndpoint>();

        /// <summary>
        /// TCP endpoints. Never null.
        /// </summary>
        public List<ServerTcpEndpoint> TcpEndpoints { get; set; } = new List<ServerTcpEndpoint>();

        /// <summary>
        /// Origin servers. Never null.
        /// </summary>
        public List<ServerOrigin> Origins { get; set; } = new List<ServerOrigin>();
    }
}
