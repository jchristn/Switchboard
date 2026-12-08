namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// <c>Database</c> in <c>sb.json</c>. The harness always uses a fresh SQLite file in the server's working directory.
    /// </summary>
    public class ServerDatabaseSection
    {
        /// <summary>
        /// Database type. Never null.
        /// </summary>
        public string Type { get; set; } = "Sqlite";

        /// <summary>
        /// SQLite file, relative to the server's working directory. Never null.
        /// </summary>
        public string Filename { get; set; } = "./switchboard.db";
    }
}
