namespace Test.Benchmark.Topology
{
    using System.Collections.Generic;

    /// <summary>
    /// A set of interchangeable stub origins behind one route. A request routed to the group is correct when the
    /// response comes from any origin in <see cref="Origins"/>.
    /// </summary>
    public class TopologyGroup
    {
        /// <summary>
        /// Group identifier, also the path prefix the group owns (<c>/{Id}/...</c>). Never null.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// HTTP listener identifiers the group's endpoints are bound to. Empty means every listener (an endpoint with no
        /// <c>Listeners</c>). Never null.
        /// </summary>
        public List<string> ListenerIds { get; set; } = new List<string>();

        /// <summary>
        /// The group's origins. Never null.
        /// </summary>
        public List<TopologyOrigin> Origins { get; set; } = new List<TopologyOrigin>();
    }
}
