namespace Test.Benchmark.Probes
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
    using Test.Benchmark.Load;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Topology;

    /// <summary>
    /// Runs one TCP probe and scores it: the greeting names the origin (and so the group) a connection reached, and every
    /// expected checksum and PROXY header description is computed by the harness, never taken from the stub or the
    /// proxy. Stateless; thread safe.
    /// </summary>
    public static class TcpProbeExecutor
    {
        #region Public-Members

        /// <summary>
        /// Milliseconds a negative probe waits for Switchboard to close the connection.
        /// </summary>
        public const int NegativeWaitMs = 3000;

        /// <summary>
        /// Timeout of one probe, milliseconds.
        /// </summary>
        public const int ProbeTimeoutMs = 60000;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a probe.
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <param name="probe">Probe (from <see cref="TcpProbeSetBuilder"/>).</param>
        /// <param name="arm">Arm. Negative probes only make sense through Switchboard.</param>
        /// <param name="repeat">Repeat index; in the direct arm it picks the origin, round robin.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Outcome. Never null.</returns>
        /// <exception cref="InvalidOperationException">Thrown for a negative probe in the direct arm.</exception>
        public static async Task<ProbeOutcome> RunAsync(BenchTopology topology, Probe probe, ArmEnum arm, int repeat, CancellationToken token)
        {
            ProbeOutcome outcome = new ProbeOutcome
            {
                ProbeId = probe.Id,
                Type = probe.Type,
                Category = probe.Category,
                Arm = arm == ArmEnum.Switchboard ? "switchboard" : "direct",
                Repeat = repeat
            };
            TopologyTcpListener listener = topology.TcpListeners.First(l => l.Id == probe.ListenerId);
            Stopwatch sw = Stopwatch.StartNew();

            if (probe.Kind == ProbeKindEnum.Negative)
            {
                if (arm != ArmEnum.Switchboard) throw new InvalidOperationException("Negative probes have no direct arm.");
                await RunNegativeAsync(listener, outcome, token).ConfigureAwait(false);
                outcome.LatencyMs = sw.Elapsed.TotalMilliseconds;
                return outcome;
            }

            IPEndPoint endpoint;
            string? directHeader = null;
            if (arm == ArmEnum.Switchboard)
            {
                endpoint = new IPEndPoint(IPAddress.Loopback, listener.Port);
            }
            else
            {
                TopologyGroup group = topology.TcpGroup(probe.ExpectedGroup ?? listener.GroupId);
                endpoint = new IPEndPoint(IPAddress.Loopback, group.Origins[repeat % group.Origins.Count].Port);
                if (listener.ProxyProtocolV2) directHeader = listener.Id;
            }

            using (TcpStubConnection c = await TcpStubConnection.OpenAsync(endpoint, directHeader, ProbeTimeoutMs, token).ConfigureAwait(false))
            {
                if (c.Error != null)
                {
                    outcome.Error = "connect: " + c.Error;
                    outcome.IntegrityChecked = IsPayload(probe.Kind);
                    outcome.LatencyMs = sw.Elapsed.TotalMilliseconds;
                    return outcome;
                }

                outcome.StubId = c.Greeting!.OriginId;
                outcome.RouteCorrect = String.Equals(c.Greeting.GroupId, probe.ExpectedGroup, StringComparison.Ordinal);
                outcome.IntegrityChecked = IsPayload(probe.Kind);
                outcome.IntegrityCorrect = !outcome.IntegrityChecked;

                string? error;
                switch (probe.Kind)
                {
                    case ProbeKindEnum.ProxyHeader:
                        string expected = listener.ProxyProtocolV2 && c.LocalEndPoint != null
                            ? TcpStubProtocol.Describe(c.LocalEndPoint, endpoint, listener.Id)
                            : TcpStubProtocol.NoProxyHeader;
                        error = String.Equals(c.Greeting.Proxy, expected, StringComparison.Ordinal)
                            ? await c.OnceAsync(Array.Empty<byte>(), ProbeTimeoutMs).ConfigureAwait(false)
                            : "PROXY header '" + c.Greeting.Proxy + "', expected '" + expected + "'";
                        break;
                    case ProbeKindEnum.Echo:
                        error = await EchoAsync(c, probe, outcome).ConfigureAwait(false);
                        break;
                    case ProbeKindEnum.Upload:
                        error = await UploadAsync(c, probe, outcome).ConfigureAwait(false);
                        break;
                    case ProbeKindEnum.Download:
                        error = await DownloadAsync(c, probe, outcome).ConfigureAwait(false);
                        break;
                    default:
                        error = await c.OnceAsync(new byte[] { 0x42 }, ProbeTimeoutMs).ConfigureAwait(false);
                        break;
                }

                outcome.LatencyMs = sw.Elapsed.TotalMilliseconds;
                if (!outcome.RouteCorrect && error == null) error = "misroute: group " + c.Greeting.GroupId + " answered";
                outcome.Error = error;
                outcome.Passed = error == null && outcome.RouteCorrect && outcome.IntegrityCorrect;
                return outcome;
            }
        }

        #endregion

        #region Private-Methods

        private static bool IsPayload(ProbeKindEnum kind)
        {
            return kind == ProbeKindEnum.Echo || kind == ProbeKindEnum.Upload || kind == ProbeKindEnum.Download;
        }

        private static async Task RunNegativeAsync(TopologyTcpListener listener, ProbeOutcome outcome, CancellationToken token)
        {
            IPEndPoint endpoint = new IPEndPoint(IPAddress.Loopback, listener.Port);
            using (TcpStubConnection c = await TcpStubConnection.OpenAsync(endpoint, null, NegativeWaitMs, token).ConfigureAwait(false))
            {
                if (c.Greeting != null)
                {
                    outcome.StubId = c.Greeting.OriginId;
                    outcome.Error = "reached stub " + c.Greeting.OriginId + " through a listener with no endpoint";
                    return;
                }

                // Closed or reset after the accept is correct. A refused connect means the listener is not bound.
                bool closed = c.Error == "closed-before-greeting" || c.Error == "socket-" + SocketError.ConnectionReset;
                outcome.RouteCorrect = closed;
                outcome.IntegrityCorrect = true;
                outcome.Passed = closed;
                if (!closed) outcome.Error = "expected Switchboard to close the connection, got " + (c.Error ?? "an open connection");
            }
        }

        private static Task<string?> EchoAsync(TcpStubConnection c, Probe probe, ProbeOutcome outcome)
        {
            return c.GuardAsync(ProbeTimeoutMs, async (CancellationToken t) =>
            {
                NetworkStream stream = c.Stream!;
                await stream.WriteAsync(TcpStubProtocol.Command(TcpStubProtocol.CommandEcho), t).ConfigureAwait(false);
                Task writer = Task.Run(async () =>
                {
                    await PayloadGenerator.WriteAsync(stream, probe.Size, probe.Seed, t).ConfigureAwait(false);
                    c.Socket.Shutdown(SocketShutdown.Send);
                }, t);
                string received = await HashToEndAsync(stream, outcome, t).ConfigureAwait(false);
                await writer.ConfigureAwait(false);
                return Check(outcome, received, probe);
            });
        }

        private static Task<string?> UploadAsync(TcpStubConnection c, Probe probe, ProbeOutcome outcome)
        {
            return c.GuardAsync(ProbeTimeoutMs, async (CancellationToken t) =>
            {
                NetworkStream stream = c.Stream!;
                await stream.WriteAsync(TcpStubProtocol.Command(TcpStubProtocol.CommandUpload), t).ConfigureAwait(false);
                await PayloadGenerator.WriteAsync(stream, probe.Size, probe.Seed, t).ConfigureAwait(false);
                c.Socket.Shutdown(SocketShutdown.Send);

                TcpLineReader reader = new TcpLineReader(TcpStubProtocol.MaxLineBytes, TcpStubProtocol.MaxLineBytes);
                string? answer = await reader.ReadLineAsync(stream, t).ConfigureAwait(false);
                if (answer == null) return "closed before the upload answer";
                if (reader.Buffered.Length > 0 || await stream.ReadAsync(new byte[16], t).ConfigureAwait(false) != 0) return "bytes after the upload answer";
                return Check(outcome, answer, probe);
            });
        }

        private static Task<string?> DownloadAsync(TcpStubConnection c, Probe probe, ProbeOutcome outcome)
        {
            return c.GuardAsync(ProbeTimeoutMs, async (CancellationToken t) =>
            {
                NetworkStream stream = c.Stream!;
                string command = TcpStubProtocol.CommandDownload + " " + probe.Size.ToString(CultureInfo.InvariantCulture) + " "
                    + probe.Seed.ToString(CultureInfo.InvariantCulture) + "\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(command), t).ConfigureAwait(false);
                string received = await HashToEndAsync(stream, outcome, t).ConfigureAwait(false);
                return Check(outcome, received, probe);
            });
        }

        private static string? Check(ProbeOutcome outcome, string received, Probe probe)
        {
            string expected = StubProtocol.UploadAnswer(probe.Size, PayloadGenerator.Sha256(probe.Size, probe.Seed));
            outcome.IntegrityCorrect = String.Equals(received, expected, StringComparison.Ordinal);
            return outcome.IntegrityCorrect ? null : "received " + received + ", expected " + expected;
        }

        private static async Task<string> HashToEndAsync(Stream stream, ProbeOutcome outcome, CancellationToken token)
        {
            using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer = new byte[PayloadGenerator.ChunkSize];
                long length = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    length += read;
                }
                outcome.BytesReceived = length;
                return StubProtocol.UploadAnswer(length, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
            }
        }

        #endregion
    }
}
