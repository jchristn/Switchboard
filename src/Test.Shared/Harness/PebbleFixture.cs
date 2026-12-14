#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Net.Http;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Pebble (Let's Encrypt's test ACME server) and its DNS stub (pebble-challtestsrv) in Docker, for the ACME tests.
    /// The DNS stub answers every name with the Docker host's address, so Pebble validates HTTP-01 challenges against
    /// a listener on this machine at <see cref="ChallengePort"/>. For DNS-01 (7.4.0), the stub's TXT records are set
    /// through its management API (<see cref="SetTxtAsync"/>), and its DNS port is published at <see cref="DnsPort"/> so
    /// the propagation check can ask it. Dispose removes the containers and their network.
    /// Needs Docker; <see cref="SkipReason"/> says why the tests cannot run when it is missing.
    /// </summary>
    public sealed class PebbleFixture : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Pebble image (pinned).
        /// </summary>
        public const string PebbleImage = "ghcr.io/letsencrypt/pebble:2.10.3";

        /// <summary>
        /// DNS stub image (pinned).
        /// </summary>
        public const string ChallTestSrvImage = "ghcr.io/letsencrypt/pebble-challtestsrv:2.10.3";

        /// <summary>
        /// External account binding key identifier configured when <c>eab</c> is on.
        /// </summary>
        public const string EabKeyId = "kid-1";

        /// <summary>
        /// External account binding HMAC key for <see cref="EabKeyId"/> (from Pebble's sample configuration).
        /// </summary>
        public const string EabHmacKey = "zWNDZM6eQGHWpSRTPal5eIUYFTu7EajVIoguysqZ9wG44nMEtx3MUAsUDkMTQ12W";

        /// <summary>
        /// A name Pebble refuses to issue for.
        /// </summary>
        public const string BlockedDomain = "blocked-domain.example";

        /// <summary>
        /// Why Docker-based tests cannot run here, or null when they can. Set SWITCHBOARD_SKIP_DOCKER_TESTS=1 to skip them.
        /// </summary>
        public static string? SkipReason => _SkipReason.Value;

        /// <summary>
        /// Address the HTTP-01 listener should bind so Pebble's container can reach it: loopback with Docker Desktop
        /// (which forwards the host gateway to it), every interface elsewhere.
        /// </summary>
        public static string ChallengeBindAddress => RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "*" : "127.0.0.1";

        /// <summary>
        /// Pebble's ACME directory URL.
        /// </summary>
        public string DirectoryUrl { get; }

        /// <summary>
        /// Port Pebble validates HTTP-01 challenges on (where the Switchboard challenge listener must be).
        /// </summary>
        public int ChallengePort { get; }

        /// <summary>
        /// Port on 127.0.0.1 where the DNS stub answers (UDP and TCP), for <c>Acme.Dns.Resolvers</c>.
        /// </summary>
        public int DnsPort { get; }

        /// <summary>
        /// The DNS stub's management API (<c>/set-txt</c>, <c>/clear-txt</c>, ...).
        /// </summary>
        public string ChallTestSrvUrl { get; }

        /// <summary>
        /// Pebble's management API (<c>/roots/0</c>, <c>/set-renewal-info/</c>, ...).
        /// </summary>
        public string ManagementUrl => "https://127.0.0.1:" + _ManagementPort;

        /// <summary>
        /// PEM file of the CA that signed Pebble's own HTTPS certificate (for <c>Acme.TrustedCaCertificateFile</c>).
        /// </summary>
        public string CaFile { get; }

        #endregion

        #region Private-Members

        private static readonly Lazy<string?> _SkipReason = new Lazy<string?>(DetectSkipReason, LazyThreadSafetyMode.ExecutionAndPublication);
        private static readonly object _Lock = new object();
        private static string? _HostAddress;
        private static string? _MinicaPem;
        private readonly string _Id = Guid.NewGuid().ToString("N").Substring(0, 10);
        private readonly string _TempDir;
        private readonly int _ManagementPort;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start Pebble and the DNS stub and wait for the directory.
        /// </summary>
        /// <param name="challengePort">Port Pebble validates HTTP-01 on.</param>
        /// <param name="eab">Require external account binding (with <see cref="EabKeyId"/>).</param>
        /// <param name="nonceRejectPercent">Share of valid nonces Pebble rejects as bad, to exercise retries. Pebble's default is 5.</param>
        public PebbleFixture(int challengePort, bool eab = false, int nonceRejectPercent = 5)
        {
            if (SkipReason != null) throw new InvalidOperationException(SkipReason);
            ChallengePort = challengePort;
            int acmePort = TestPorts.Next();
            _ManagementPort = TestPorts.Next();
            DnsPort = TestPorts.Next();
            int challManagementPort = TestPorts.Next();
            ChallTestSrvUrl = "http://127.0.0.1:" + challManagementPort;
            DirectoryUrl = "https://127.0.0.1:" + acmePort + "/dir";
            _TempDir = Path.Combine(Path.GetTempPath(), "sb_pebble_" + _Id);
            Directory.CreateDirectory(_TempDir);

            CaFile = Path.Combine(_TempDir, "pebble-minica.pem");
            File.WriteAllText(CaFile, MinicaPem());

            string config = "{\"pebble\":{"
                + "\"listenAddress\":\"0.0.0.0:14000\",\"managementListenAddress\":\"0.0.0.0:15000\","
                + "\"certificate\":\"test/certs/localhost/cert.pem\",\"privateKey\":\"test/certs/localhost/key.pem\","
                + "\"httpPort\":" + challengePort + ",\"tlsPort\":5001,\"ocspResponderURL\":\"\","
                + "\"externalAccountBindingRequired\":" + (eab ? "true" : "false") + ","
                + (eab ? "\"externalAccountMACKeys\":{\"" + EabKeyId + "\":\"" + EabHmacKey + "\"}," : "")
                + "\"domainBlocklist\":[\"" + BlockedDomain + "\"],"
                + "\"retryAfter\":{\"authz\":1,\"order\":1},\"keyAlgorithm\":\"ecdsa\","
                + "\"profiles\":{\"default\":{\"description\":\"default\",\"validityPeriod\":7776000}}}}";
            string configPath = Path.Combine(_TempDir, "pebble-config.json");
            File.WriteAllText(configPath, config);

            string network = "sbacme-" + _Id;
            string dns = "sbacme-dns-" + _Id;
            string pebble = "sbacme-pebble-" + _Id;
            try
            {
                Docker("network create " + network, 30000);
                Docker("run -d --rm --name " + dns + " --network " + network
                    + " -p 127.0.0.1:" + DnsPort + ":8053/udp -p 127.0.0.1:" + DnsPort + ":8053/tcp -p 127.0.0.1:" + challManagementPort + ":8055"
                    + " " + ChallTestSrvImage
                    + " -defaultIPv4 " + HostAddress() + " -defaultIPv6 \"\" -http01 \"\" -https01 \"\" -tlsalpn01 \"\" -doh \"\"", 120000);
                Docker("run -d --rm --name " + pebble + " --network " + network
                    + " -p 127.0.0.1:" + acmePort + ":14000 -p 127.0.0.1:" + _ManagementPort + ":15000"
                    + " -e PEBBLE_VA_NOSLEEP=1 -e PEBBLE_WFE_NONCEREJECT=" + nonceRejectPercent
                    + " -v " + configPath + ":/pebble-config.json:ro " + PebbleImage
                    + " -config /pebble-config.json -dnsserver " + dns + ":8053", 120000);
                WaitForDirectory();
                WaitForChallTestSrv();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Pebble's root CA for issued certificates (it is generated when Pebble starts).
        /// </summary>
        /// <returns>Root certificate.</returns>
        public X509Certificate2 IssuingRoot()
        {
            using HttpClient http = TrustingClient();
            string pem = http.GetStringAsync("https://127.0.0.1:" + _ManagementPort + "/roots/0").GetAwaiter().GetResult();
            return X509Certificate2.CreateFromPem(pem);
        }

        /// <summary>
        /// Add a TXT value at a name on the DNS stub (it keeps every value added).
        /// </summary>
        /// <param name="name">Record name.</param>
        /// <param name="value">Value.</param>
        /// <returns>Task.</returns>
        public async Task SetTxtAsync(string name, string value)
        {
            await PostChallTestSrvAsync("/set-txt", "{\"host\":\"" + name.TrimEnd('.') + ".\",\"value\":\"" + value + "\"}").ConfigureAwait(false);
        }

        /// <summary>
        /// Remove every TXT value at a name on the DNS stub.
        /// </summary>
        /// <param name="name">Record name.</param>
        /// <returns>Task.</returns>
        public async Task ClearTxtAsync(string name)
        {
            await PostChallTestSrvAsync("/clear-txt", "{\"host\":\"" + name.TrimEnd('.') + ".\"}").ConfigureAwait(false);
        }

        /// <summary>
        /// Override Pebble's renewal information (ARI) for a certificate.
        /// </summary>
        /// <param name="certificatePem">The certificate, PEM.</param>
        /// <param name="ariJson">The renewalInfo JSON to answer with.</param>
        /// <returns>Task.</returns>
        public async Task SetRenewalInfoAsync(string certificatePem, string ariJson)
        {
            using HttpClient http = TrustingClient();
            string body = System.Text.Json.JsonSerializer.Serialize(new { Certificate = certificatePem, ARIResponse = ariJson });
            using HttpResponseMessage resp = await http.PostAsync(ManagementUrl + "/set-renewal-info/", new StringContent(body, Encoding.UTF8, "application/json")).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("set-renewal-info failed: " + (int)resp.StatusCode + " " + await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
        }

        /// <summary>
        /// Pebble's container log, for diagnosing a failed test.
        /// </summary>
        /// <returns>Log text.</returns>
        public string Logs()
        {
            return Run("docker", "logs sbacme-pebble-" + _Id, 15000).Output;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            Run("docker", "rm -f sbacme-pebble-" + _Id + " sbacme-dns-" + _Id, 60000);
            Run("docker", "network rm sbacme-" + _Id, 30000);
            try
            {
                Directory.Delete(_TempDir, true);
            }
            catch (IOException)
            {
            }
        }

        #endregion

        #region Private-Methods

        private void WaitForDirectory()
        {
            using HttpClient http = TrustingClient();
            DateTime deadline = DateTime.UtcNow.AddSeconds(60);
            Exception? last = null;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    string body = http.GetStringAsync(DirectoryUrl).GetAwaiter().GetResult();
                    if (body.Contains("newOrder", StringComparison.Ordinal)) return;
                }
                catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException)
                {
                    last = e;
                }
                Thread.Sleep(250);
            }
            throw new InvalidOperationException("Pebble did not start: " + last?.Message + Environment.NewLine + Logs());
        }

        private void WaitForChallTestSrv()
        {
            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            Exception? last = null;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    using HttpResponseMessage resp = http.PostAsync(ChallTestSrvUrl + "/clear-txt", new StringContent("{\"host\":\"ready.sbtest.example.\"}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
                    if (resp.IsSuccessStatusCode) return;
                }
                catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException)
                {
                    last = e;
                }
                Thread.Sleep(250);
            }
            throw new InvalidOperationException("pebble-challtestsrv did not start: " + last?.Message);
        }

        private async Task PostChallTestSrvAsync(string path, string json)
        {
            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using HttpResponseMessage resp = await http.PostAsync(ChallTestSrvUrl + path, new StringContent(json, Encoding.UTF8, "application/json")).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("challtestsrv " + path + " failed: " + (int)resp.StatusCode);
        }

        private static HttpClient TrustingClient()
        {
            HttpClientHandler handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
            HttpClient http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Switchboard-Tests/1.0"); // Pebble answers 400 without one
            return http;
        }

        private static string HostAddress()
        {
            lock (_Lock)
            {
                if (_HostAddress != null) return _HostAddress;
                ProcessResult r = Run("docker", "run --rm --add-host=hostgw:host-gateway alpine:latest getent ahostsv4 hostgw", 120000);
                foreach (string line in r.Output.Split('\n'))
                {
                    string first = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } parts ? parts[0] : "";
                    if (System.Net.IPAddress.TryParse(first, out _)) return _HostAddress = first;
                }
                throw new InvalidOperationException("Could not find the Docker host's address: " + r.Output);
            }
        }

        private static string MinicaPem()
        {
            lock (_Lock)
            {
                if (_MinicaPem != null) return _MinicaPem;
                string dir = Path.Combine(Path.GetTempPath(), "sb_pebble_ca_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                string container = "sbacme-ca-" + Guid.NewGuid().ToString("N").Substring(0, 10);
                try
                {
                    Docker("create --name " + container + " " + PebbleImage, 120000);
                    Docker("cp " + container + ":/test/certs/pebble.minica.pem " + Path.Combine(dir, "minica.pem"), 30000);
                    return _MinicaPem = File.ReadAllText(Path.Combine(dir, "minica.pem"));
                }
                finally
                {
                    Run("docker", "rm -f " + container, 30000);
                    try
                    {
                        Directory.Delete(dir, true);
                    }
                    catch (IOException)
                    {
                    }
                }
            }
        }

        private static string? DetectSkipReason()
        {
            if (Environment.GetEnvironmentVariable("SWITCHBOARD_SKIP_DOCKER_TESTS") == "1") return "SWITCHBOARD_SKIP_DOCKER_TESTS=1";
            try
            {
                ProcessResult r = Run("docker", "info --format {{.ServerVersion}}", 15000);
                if (r.ExitCode != 0) return "Docker is not running (docker info failed); the ACME tests need it for Pebble";
                return null;
            }
            catch (Exception e)
            {
                return "Docker is not installed (" + e.Message + "); the ACME tests need it for Pebble";
            }
        }

        private static void Docker(string args, int timeoutMs)
        {
            ProcessResult r = Run("docker", args, timeoutMs);
            if (r.ExitCode != 0) throw new InvalidOperationException("docker " + args + " failed (" + r.ExitCode + "): " + r.Output);
        }

        private static ProcessResult Run(string file, string args, int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using Process p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + file);
            StringBuilder output = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(timeoutMs))
            {
                try
                {
                    p.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }
                return new ProcessResult(-1, "timed out after " + timeoutMs + " ms: " + file + " " + args);
            }
            p.WaitForExit();
            lock (output) return new ProcessResult(p.ExitCode, output.ToString());
        }

        #endregion

        #region Private-Classes

        private sealed class ProcessResult
        {
            public int ExitCode { get; }
            public string Output { get; }

            public ProcessResult(int exitCode, string output)
            {
                ExitCode = exitCode;
                Output = output;
            }
        }

        #endregion
    }
}
