namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// <c>IO</c> on a listener in <c>sb.json</c> (Watson <c>WebserverSettings.IO</c>).
    /// </summary>
    public class ServerIoSection
    {
        /// <summary>
        /// Keep client connections open between requests. Watson's default, and so Switchboard's, is false: every
        /// response carries <c>Connection: close</c>.
        /// </summary>
        public bool EnableKeepAlive { get; set; } = false;
    }
}
