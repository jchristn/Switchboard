namespace Test.Benchmark.Load
{
    using System.Net;

    /// <summary>
    /// One TCP destination in a load mix: a Switchboard TCP listener or (direct arm) a stub origin, with the group that
    /// must greet.
    /// </summary>
    public class TcpLoadTarget
    {
        /// <summary>
        /// Where to connect. Never null.
        /// </summary>
        public IPEndPoint Endpoint { get; set; } = new IPEndPoint(IPAddress.Loopback, 0);

        /// <summary>
        /// Group that must greet. Never null.
        /// </summary>
        public string ExpectedGroup { get; set; } = "";

        /// <summary>
        /// Non-null when the harness itself must send a PROXY v2 header naming this listener (direct arm to a stub that
        /// expects one).
        /// </summary>
        public string? ProxyV2ListenerId { get; set; } = null;
    }
}
