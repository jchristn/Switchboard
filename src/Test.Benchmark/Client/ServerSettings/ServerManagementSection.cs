namespace Test.Benchmark.Client.ServerSettings
{
    /// <summary>
    /// <c>Management</c> in <c>sb.json</c>. The credentials are obviously fake bench values.
    /// </summary>
    public class ServerManagementSection
    {
        /// <summary>
        /// Enable the management listener. Default true.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Bind address. Never null.
        /// </summary>
        public string Hostname { get; set; } = "127.0.0.1";

        /// <summary>
        /// Port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// TLS settings. Never null.
        /// </summary>
        public ServerSslSection Ssl { get; set; } = new ServerSslSection();

        /// <summary>
        /// Admin bearer token. A bench value that says what it is. Never null.
        /// </summary>
        public string AdminToken { get; set; } = "switchboard-benchmark-admin-token-not-for-production";

        /// <summary>
        /// Require authentication on the management API. Default true.
        /// </summary>
        public bool RequireAuthentication { get; set; } = true;

        /// <summary>
        /// Secret encryption key: the all-zero demo key from <c>Docker/sb.json</c>, not a secret. Never null.
        /// </summary>
        public string SecretEncryptionKey { get; set; } = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
    }
}
