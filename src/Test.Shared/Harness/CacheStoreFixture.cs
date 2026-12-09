#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;

    /// <summary>
    /// The external response cache stores in Docker, shared by every test in the process and removed when it exits:
    /// Redis, a PepperX node in Memory mode, and a PepperX node in Durable mode with its PostgreSQL. Each PepperX node is
    /// reachable over REST (the <c>PepperX</c> store) and RESP (the <c>Redis</c> store pointed at PepperX). Started on
    /// first use. Needs Docker; <see cref="SkipReason"/> says why the tests cannot run when it is missing.
    /// </summary>
    public sealed class CacheStoreFixture
    {
        #region Public-Members

        /// <summary>
        /// Redis image (pinned; the version PepperX's own parity tests compare against).
        /// </summary>
        public const string RedisImage = "redis:8.12.1";

        /// <summary>
        /// PepperX image (pinned).
        /// </summary>
        public const string PepperXImage = "jchristn77/pepperx-server:v0.2.0";

        /// <summary>
        /// PostgreSQL image for the Durable node.
        /// </summary>
        public const string PostgresImage = "postgres:17";

        /// <summary>
        /// Memory limit of the Memory-mode node, in bytes (256 MiB).
        /// </summary>
        public const long MemoryNodeMaxBytes = 268435456L;

        /// <summary>
        /// Why Docker-based tests cannot run here, or null when they can. Set SWITCHBOARD_SKIP_DOCKER_TESTS=1 to skip them.
        /// </summary>
        public static string? SkipReason => _SkipReason.Value;

        /// <summary>
        /// The shared fixture, started on first use.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when Docker is unavailable or a container does not start.</exception>
        public static CacheStoreFixture Instance => _Instance.Value;

        /// <summary>
        /// Redis endpoint (<c>127.0.0.1:port</c>).
        /// </summary>
        public string RedisEndpoint { get; }

        /// <summary>
        /// REST URL of the Memory-mode PepperX node.
        /// </summary>
        public string PepperXMemoryUrl { get; }

        /// <summary>
        /// RESP endpoint of the Memory-mode PepperX node.
        /// </summary>
        public string PepperXMemoryResp { get; }

        /// <summary>
        /// REST URL of the Durable-mode PepperX node.
        /// </summary>
        public string PepperXDurableUrl { get; }

        /// <summary>
        /// RESP endpoint of the Durable-mode PepperX node.
        /// </summary>
        public string PepperXDurableResp { get; }

        #endregion

        #region Private-Members

        private static readonly Lazy<string?> _SkipReason = new Lazy<string?>(DetectSkipReason, LazyThreadSafetyMode.ExecutionAndPublication);
        private static readonly Lazy<CacheStoreFixture> _Instance = new Lazy<CacheStoreFixture>(() => new CacheStoreFixture(), LazyThreadSafetyMode.ExecutionAndPublication);
        private readonly string _Id = Guid.NewGuid().ToString("N").Substring(0, 10);
        private int _Removed;

        #endregion

        #region Constructors-and-Factories

        private CacheStoreFixture()
        {
            if (SkipReason != null) throw new InvalidOperationException(SkipReason);

            int redis = TestPorts.Next();
            int memRest = TestPorts.Next();
            int memResp = TestPorts.Next();
            int durRest = TestPorts.Next();
            int durResp = TestPorts.Next();
            RedisEndpoint = "127.0.0.1:" + redis;
            PepperXMemoryUrl = "http://127.0.0.1:" + memRest;
            PepperXMemoryResp = "127.0.0.1:" + memResp;
            PepperXDurableUrl = "http://127.0.0.1:" + durRest;
            PepperXDurableResp = "127.0.0.1:" + durResp;

            AppDomain.CurrentDomain.ProcessExit += (_, _) => Remove();
            try
            {
                Docker("network create " + Name("net"), 30000);
                Docker("run -d --rm --name " + Name("redis") + " -p 127.0.0.1:" + redis + ":6379 " + RedisImage, 300000);
                Docker("run -d --rm --name " + Name("pg") + " --network " + Name("net")
                    + " -e POSTGRES_USER=pepperx -e POSTGRES_PASSWORD=pepperx -e POSTGRES_DB=pepperx " + PostgresImage, 300000);
                Docker("run -d --rm --name " + Name("pxmem") + " -p 127.0.0.1:" + memRest + ":8000 -p 127.0.0.1:" + memResp + ":6379"
                    + " -e PEPPERX_MODE=Memory -e PEPPERX_MEMORY_MAX_BYTES=" + MemoryNodeMaxBytes
                    + " -e PEPPERX_MEMORY_EVICTION_POLICY=allkeys-lru -e PEPPERX_TELEMETRY_ENABLED=false " + PepperXImage, 300000);
                WaitFor(() => Docker("exec " + Name("pg") + " pg_isready -U pepperx -d pepperx", 15000, false), "PostgreSQL");
                Docker("run -d --rm --name " + Name("pxdur") + " --network " + Name("net")
                    + " -p 127.0.0.1:" + durRest + ":8000 -p 127.0.0.1:" + durResp + ":6379"
                    + " -e PEPPERX_MODE=Durable -e PEPPERX_DB_HOSTNAME=" + Name("pg") + " -e PEPPERX_DB_PORT=5432"
                    + " -e PEPPERX_DB_DATABASE=pepperx -e PEPPERX_DB_USERNAME=pepperx -e PEPPERX_DB_PASSWORD=pepperx"
                    + " -e PEPPERX_TELEMETRY_ENABLED=false " + PepperXImage, 300000);

                WaitFor(() => Ping(RedisEndpoint), "Redis");
                WaitFor(() => Healthy(PepperXMemoryUrl, "Memory"), "PepperX (Memory mode)");
                WaitFor(() => Ping(PepperXMemoryResp), "PepperX RESP (Memory mode)");
                WaitFor(() => Healthy(PepperXDurableUrl, "Durable"), "PepperX (Durable mode)");
                WaitFor(() => Ping(PepperXDurableResp), "PepperX RESP (Durable mode)");
            }
            catch
            {
                Remove();
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Remove the containers and network. Runs at process exit; safe to call more than once.
        /// </summary>
        public void Remove()
        {
            if (Interlocked.Exchange(ref _Removed, 1) != 0) return;
            Docker("rm -f " + Name("redis") + " " + Name("pxmem") + " " + Name("pxdur") + " " + Name("pg"), 60000, false);
            Docker("network rm " + Name("net"), 30000, false);
        }

        /// <summary>
        /// Restart a PepperX node and wait until it answers on REST and RESP again.
        /// </summary>
        /// <param name="memory">True for the Memory-mode node, false for the Durable one.</param>
        /// <exception cref="InvalidOperationException">Thrown when the node does not come back.</exception>
        public void RestartPepperX(bool memory)
        {
            Docker("restart " + Name(memory ? "pxmem" : "pxdur"), 120000);
            WaitFor(() => Healthy(memory ? PepperXMemoryUrl : PepperXDurableUrl, memory ? "Memory" : "Durable"), "PepperX after restart");
            WaitFor(() => Ping(memory ? PepperXMemoryResp : PepperXDurableResp), "PepperX RESP after restart");
        }

        /// <summary>
        /// Change the Memory-mode node's memory limit and eviction policy live (<c>PUT /v1.0/admin/memory</c>).
        /// </summary>
        /// <param name="maxBytes">Limit in bytes (PepperX accepts 16 MiB and up).</param>
        /// <param name="policy">Eviction policy, for example <c>noeviction</c> or <c>allkeys-lru</c>.</param>
        /// <exception cref="InvalidOperationException">Thrown when PepperX refuses the change.</exception>
        public void SetPepperXMemoryLimit(long maxBytes, string policy)
        {
            using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using StringContent body = new StringContent("{\"MaxMemoryBytes\":" + maxBytes + ",\"EvictionPolicy\":\"" + policy + "\"}", Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = http.PutAsync(PepperXMemoryUrl + "/v1.0/admin/memory", body).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException("PepperX refused the memory change (" + (int)resp.StatusCode + "): " + resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        }

        /// <summary>
        /// Pause Redis (it accepts connections but answers nothing, so commands time out), run an action, unpause it, and wait until it answers.
        /// </summary>
        /// <param name="stopFirst">Action to run while Redis is paused; may be null.</param>
        /// <exception cref="InvalidOperationException">Thrown when Redis does not come back.</exception>
        public void RestartRedis(Action? stopFirst)
        {
            Docker("pause " + Name("redis"), 60000);
            try
            {
                stopFirst?.Invoke();
            }
            finally
            {
                Docker("unpause " + Name("redis"), 60000);
            }
            WaitFor(() => Ping(RedisEndpoint), "Redis after unpause");
        }

        #endregion

        #region Private-Methods

        private string Name(string role)
        {
            return "sbcache-" + role + "-" + _Id;
        }

        // Also used by RedisContainer.
        internal static void WaitFor(Func<bool> ready, string what)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(120))
            {
                if (ready()) return;
                Thread.Sleep(500);
            }
            throw new InvalidOperationException(what + " did not become ready within 120 s");
        }

        private static bool Healthy(string url, string mode)
        {
            try
            {
                using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                string body = http.GetStringAsync(url + "/v1.0/api/health").GetAwaiter().GetResult();
                return body.Contains("\"Mode\":\"" + mode + "\"", StringComparison.Ordinal);
            }
            catch (Exception e) when (e is HttpRequestException || e is System.Threading.Tasks.TaskCanceledException)
            {
                return false;
            }
        }

        internal static bool Ping(string endpoint)
        {
            try
            {
                string[] parts = endpoint.Split(':');
                using TcpClient client = new TcpClient();
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                client.Connect(parts[0], Int32.Parse(parts[1]));
                NetworkStream stream = client.GetStream();
                stream.Write(Encoding.ASCII.GetBytes("*1\r\n$4\r\nPING\r\n"));
                byte[] buffer = new byte[64];
                int read = stream.Read(buffer, 0, buffer.Length);
                return Encoding.ASCII.GetString(buffer, 0, read).StartsWith("+PONG", StringComparison.Ordinal);
            }
            catch (Exception e) when (e is SocketException || e is System.IO.IOException)
            {
                return false;
            }
        }

        private static string? DetectSkipReason()
        {
            if (Environment.GetEnvironmentVariable("SWITCHBOARD_SKIP_DOCKER_TESTS") == "1") return "SWITCHBOARD_SKIP_DOCKER_TESTS=1";
            try
            {
                if (!Docker("info --format {{.ServerVersion}}", 15000, false))
                    return "Docker is not running (docker info failed); the cache store tests need it for Redis and PepperX";
                return null;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException)
            {
                return "Docker is not installed (" + e.Message + "); the cache store tests need it for Redis and PepperX";
            }
        }

        internal static bool Docker(string args, int timeoutMs, bool throwOnFailure = true)
        {
            ProcessStartInfo psi = new ProcessStartInfo("docker", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using Process p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start docker");
            StringBuilder output = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            bool exited = p.WaitForExit(timeoutMs);
            if (!exited)
            {
                try
                {
                    p.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }
            }
            else
            {
                p.WaitForExit();
            }

            bool ok = exited && p.ExitCode == 0;
            if (!ok && throwOnFailure)
            {
                string text;
                lock (output) text = output.ToString();
                throw new InvalidOperationException("docker " + args + " failed (" + (exited ? p.ExitCode.ToString() : "timed out") + "): " + text);
            }
            return ok;
        }

        #endregion
    }
}
