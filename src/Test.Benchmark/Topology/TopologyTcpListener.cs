namespace Test.Benchmark.Topology
{
    /// <summary>
    /// One Switchboard TCP listener (<c>Listeners.Tcp[]</c>) in the benchmark topology, with the TCP endpoint bound to
    /// it (if any).
    /// </summary>
    public class TopologyTcpListener
    {
        /// <summary>
        /// Listener identifier, also the TCP endpoint identifier. Never null.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Loopback port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Identifier of the TCP group the listener's endpoint relays to. Empty for a listener with no TCP endpoint,
        /// whose connections Switchboard must close without reaching any origin (negative probe). Never null.
        /// </summary>
        public string GroupId { get; set; } = "";

        /// <summary>
        /// True when the listener's endpoint sends a PROXY protocol v2 header (<c>ProxyProtocol</c> <c>V2</c>), and its
        /// stubs expect one.
        /// </summary>
        public bool ProxyProtocolV2 { get; set; } = false;

        /// <summary>
        /// True when a TCP endpoint serves the listener.
        /// </summary>
        public bool HasEndpoint
        {
            get { return GroupId.Length > 0; }
        }
    }
}
