namespace Test.Benchmark.Topology
{
    /// <summary>
    /// One Switchboard HTTP listener (<c>Listeners.Http[]</c>) in the benchmark topology.
    /// </summary>
    public class TopologyListener
    {
        /// <summary>
        /// Listener identifier. Never null.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Loopback port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Identifier of the group that serves <c>/api/...</c> on this listener. Every listener serves the same
        /// <c>/api/</c> path from a different group, so a request that lands on the wrong group shows a listener
        /// binding error. Never null.
        /// </summary>
        public string GroupId { get; set; } = "";

        /// <summary>
        /// Base URL, for example <c>http://127.0.0.1:26000</c>. Never null.
        /// </summary>
        public string BaseUrl
        {
            get { return "http://127.0.0.1:" + Port; }
        }
    }
}
