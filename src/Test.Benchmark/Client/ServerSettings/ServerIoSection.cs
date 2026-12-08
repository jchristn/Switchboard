namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// <c>IO</c> on a listener in <c>sb.json</c> (Watson <c>WebserverSettings.IO</c>).
    /// </summary>
    public class ServerIoSection
    {
        /// <summary>
        /// Keep client connections open between requests. Switchboard's default since v7 is true; false (Watson's
        /// default, and v6's behavior) answers every response with <c>Connection: close</c>.
        /// </summary>
        public bool EnableKeepAlive { get; set; } = true;
    }
}
