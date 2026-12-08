namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// One <c>Listeners.Tcp[]</c> entry in <c>sb.json</c>. Switchboard's defaults apply to everything not set here
    /// (backlog 512, no connection limit, keepalive and NoDelay on).
    /// </summary>
    public class ServerTcpListener
    {
        /// <summary>
        /// Listener identifier. Never null.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Bind address. Never null.
        /// </summary>
        public string IpAddress { get; set; } = "127.0.0.1";

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Read the server name from a TLS ClientHello (shipped default true).
        /// </summary>
        public bool CaptureSni { get; set; } = true;
    }
}
