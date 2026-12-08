namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// One <c>Listeners.Http[]</c> entry in <c>sb.json</c>. Watson defaults apply to everything not set here.
    /// </summary>
    public class ServerHttpListener
    {
        /// <summary>
        /// Listener identifier. Never null.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Bind address. Never null.
        /// </summary>
        public string Hostname { get; set; } = "127.0.0.1";

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// TLS settings. Never null.
        /// </summary>
        public ServerSslSection Ssl { get; set; } = new ServerSslSection();

        /// <summary>
        /// Connection settings. Never null.
        /// </summary>
        public ServerIoSection IO { get; set; } = new ServerIoSection();
    }
}
