namespace Test.Benchmark.Client.ServerSettings
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One TCP endpoint (<c>TcpEndpoints[]</c>) in <c>sb.json</c>. Switchboard's defaults apply to the fields not set
    /// here (connect timeout 5000 ms, no idle or lifetime limit, IP filter off).
    /// </summary>
    public class ServerTcpEndpoint
    {
        /// <summary>
        /// Endpoint identifier. Never null.
        /// </summary>
        public string Identifier { get; set; } = "";

        /// <summary>
        /// Display name. Never null.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// TCP listener identifier. Never null.
        /// </summary>
        public string Listener { get; set; } = "";

        /// <summary>
        /// Origin identifiers (origins of type <c>Tcp</c>). Never null.
        /// </summary>
        public List<string> OriginServers { get; set; } = new List<string>();

        /// <summary>
        /// Load-balancing mode name. Never null.
        /// </summary>
        public string LoadBalancing { get; set; } = "RoundRobin";

        /// <summary>
        /// Milliseconds open connections get to finish when their origin drains or the endpoint goes away.
        /// </summary>
        public int DrainTimeoutMs { get; set; } = 30000;

        /// <summary>
        /// <c>None</c> or <c>V2</c> (send a PROXY protocol v2 header to the origin). Never null.
        /// </summary>
        public string ProxyProtocol { get; set; } = "None";

        /// <summary>
        /// TCP session handler key (<c>--hooks tcp-handler</c>). Null leaves it out of the file (the byte relay).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Handler { get; set; } = null;
    }
}
