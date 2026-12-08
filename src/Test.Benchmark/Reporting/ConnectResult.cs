namespace Test.Benchmark.Reporting
{
    using Test.Benchmark.Metrics;

    /// <summary>
    /// Connection setup results for one arm: sequential new connections, a parallel connection rate, and (through
    /// Switchboard) the server memory held per idle keep-alive connection.
    /// </summary>
    public class ConnectResult
    {
        /// <summary>
        /// Arm name. Never null.
        /// </summary>
        public string Arm { get; set; } = "";

        /// <summary>
        /// TCP connect time (SYN to established), milliseconds. Never null.
        /// </summary>
        public LatencySummary ConnectMs { get; set; } = new LatencySummary();

        /// <summary>
        /// First request on a new connection: connect, send, and the whole response, milliseconds. Never null.
        /// </summary>
        public LatencySummary FirstRequestMs { get; set; } = new LatencySummary();

        /// <summary>
        /// New connections per second, each carrying one request, with <see cref="ParallelConcurrency"/> workers. Never null.
        /// </summary>
        public LatencySummary Parallel { get; set; } = new LatencySummary();

        /// <summary>
        /// Workers in the parallel phase.
        /// </summary>
        public int ParallelConcurrency { get; set; } = 0;

        /// <summary>
        /// Idle keep-alive connections held open for the memory measurement (0 when skipped).
        /// </summary>
        public int HeldConnections { get; set; } = 0;

        /// <summary>
        /// Held connections that completed their request and stayed open.
        /// </summary>
        public int HeldConnectionsOpen { get; set; } = 0;

        /// <summary>
        /// Server resident memory growth per held connection, bytes (0 when not measured).
        /// </summary>
        public double ServerBytesPerConnection { get; set; } = 0;
    }
}
