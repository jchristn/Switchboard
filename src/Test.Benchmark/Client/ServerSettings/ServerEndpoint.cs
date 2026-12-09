namespace Test.Benchmark.Client.ServerSettings
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One HTTP endpoint (<c>Endpoints[]</c>) in <c>sb.json</c>.
    /// </summary>
    public class ServerEndpoint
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
        /// Listener identifiers the endpoint serves; empty serves every listener. Never null.
        /// </summary>
        public List<string> Listeners { get; set; } = new List<string>();

        /// <summary>
        /// Unauthenticated routes. Never null.
        /// </summary>
        public ServerEndpointGroup Unauthenticated { get; set; } = new ServerEndpointGroup();

        /// <summary>
        /// Origin identifiers. Never null.
        /// </summary>
        public List<string> OriginServers { get; set; } = new List<string>();

        /// <summary>
        /// Load-balancing mode name. Never null.
        /// </summary>
        public string LoadBalancing { get; set; } = "RoundRobin";

        /// <summary>
        /// Additional origins tried after a transport failure on an idempotent request.
        /// </summary>
        public int MaxRetries { get; set; } = 0;

        /// <summary>
        /// Request timeout in milliseconds.
        /// </summary>
        public int TimeoutMs { get; set; } = 30000;

        /// <summary>
        /// The endpoint's <c>Hooks</c> policy, for the hook arms (<c>--hooks</c>). Null leaves it out of the file, as
        /// every run before 7.1.0 did.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ServerHooksSection? Hooks { get; set; } = null;
    }
}
