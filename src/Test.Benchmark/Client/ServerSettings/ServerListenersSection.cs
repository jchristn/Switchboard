namespace Test.Benchmark.Client.ServerSettings
{
    using System.Collections.Generic;

    /// <summary>
    /// <c>Listeners</c> in <c>sb.json</c>.
    /// </summary>
    /// <remarks>
    /// TODO (TCP, V7_PLAN.md T1): add <c>Tcp</c> (Id, IpAddress, Port, MaxConnections, KeepAlive) and a top-level
    /// <c>TcpEndpoints</c> list on <see cref="ServerSettingsDocument"/> when TCP scenarios are added.
    /// </remarks>
    public class ServerListenersSection
    {
        /// <summary>
        /// HTTP listeners. Never null.
        /// </summary>
        public List<ServerHttpListener> Http { get; set; } = new List<ServerHttpListener>();
    }
}
