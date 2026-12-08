namespace Test.Benchmark.Topology
{
    /// <summary>
    /// One stub origin in the benchmark topology.
    /// </summary>
    public class TopologyOrigin
    {
        /// <summary>
        /// Origin identifier, used as the Switchboard origin <c>Identifier</c> and returned by the stub in
        /// <c>X-Stub-Id</c>. Never null.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Identifier of the group the origin belongs to, returned by the stub in <c>X-Stub-Group</c>. Never null.
        /// </summary>
        public string GroupId { get; set; } = "";

        /// <summary>
        /// Loopback port the stub listens on.
        /// </summary>
        public int Port { get; set; } = 0;
    }
}
