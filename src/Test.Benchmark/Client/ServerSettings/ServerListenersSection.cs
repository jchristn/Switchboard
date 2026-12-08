namespace Test.Benchmark.Client.ServerSettings
{
    using System.Collections.Generic;

    /// <summary>
    /// <c>Listeners</c> in <c>sb.json</c>.
    /// </summary>
    public class ServerListenersSection
    {
        /// <summary>
        /// HTTP listeners. Never null.
        /// </summary>
        public List<ServerHttpListener> Http { get; set; } = new List<ServerHttpListener>();

        /// <summary>
        /// TCP listeners. Never null.
        /// </summary>
        public List<ServerTcpListener> Tcp { get; set; } = new List<ServerTcpListener>();
    }
}
