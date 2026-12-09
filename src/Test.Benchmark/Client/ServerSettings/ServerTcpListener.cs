namespace Test.Benchmark.Client.ServerSettings
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One <c>Listeners.Tcp[]</c> entry in <c>sb.json</c>. Switchboard's defaults apply to everything not set here
    /// (backlog 512, no connection limit, keepalive and NoDelay on).
    /// </summary>
    public class ServerTcpListener
    {
        /// <summary>
        /// Listener identifier. Never null.
        /// </summary>
        public string Id { get; set; } = "";

        /// <summary>
        /// Bind address. Never null.
        /// </summary>
        public string IpAddress { get; set; } = "127.0.0.1";

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Read the server name from a TLS ClientHello (shipped default true).
        /// </summary>
        public bool CaptureSni { get; set; } = true;

        /// <summary>
        /// Inbound PROXY protocol (<c>None</c>, <c>V2</c>, <c>V2Optional</c>), for <c>--inbound-proxy-v2</c>. Null leaves it
        /// out of the file (Switchboard's default, <c>None</c>).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? AcceptProxyProtocol { get; set; } = null;

        /// <summary>
        /// Peers trusted to send a PROXY header. Null leaves it out of the file.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? TrustedProxies { get; set; } = null;
    }
}
