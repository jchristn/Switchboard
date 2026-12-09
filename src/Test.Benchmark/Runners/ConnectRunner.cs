namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
    using Test.Benchmark.Load;
    using Test.Benchmark.Metrics;
    using Test.Benchmark.Reporting;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Sut;
    using Test.Benchmark.Topology;

    /// <summary>
    /// <c>connect</c>: connection setup time, new connections per second, and server memory per idle keep-alive
    /// connection, through Switchboard and straight to a stub. Each new connection carries one HTTP/1.1 request written
    /// by hand, so no client pool hides the cost. With <c>--protocol tcp</c>, each new connection goes through a TCP
    /// listener (and the PROXY v2 listener as its own arm) and carries one echo (<see cref="TcpEchoExchange"/>); the held
    /// connections give the server memory per relayed TCP connection.
    /// </summary>
    public class ConnectRunner : ICommandRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name
        {
            get { return "connect"; }
        }

        /// <inheritdoc />
        public string Description
        {
            get { return "Connection setup time, connections per second, and memory per held connection."; }
        }

        #endregion

        #region Private-Members

        /// <summary>
        /// Client address written in the inbound PROXY v2 header with <c>--inbound-proxy-v2</c> (a TEST-NET-1 address, as a
        /// load balancer would report a remote client).
        /// </summary>
        private static readonly IPEndPoint InboundProxySource = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40000);

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            BenchmarkArguments a = context.Arguments;
            StackOptions stackOptions = StackOptions.FromArguments(context);
            string protocol = RunnerSupport.Protocol(context);
            bool tcp = protocol == RunnerSupport.ProtocolTcp;
            string label = a.GetString("label", "") ?? "";
            int connections = a.GetInt("connections", 500, 1, 100000);
            int parallel = a.GetInt("connect-concurrency", 16, 1, 1024);
            double duration = a.GetDouble("duration", 3);
            int hold = a.GetInt("hold", 1000, 0, 20000);
            bool direct = a.GetBool("direct", true);
            bool proxyV2 = tcp && a.GetBool("proxy-v2", true);
            int size = tcp ? a.GetInt("size", 64, 1, 1048576) : 0;
            bool scrub = a.GetBool("scrub", false);
            if (protocol.Length == 0 || !RunnerSupport.UsageOk(context)) return ExitCodes.Usage;

            const int timeoutSeconds = 30;
            using (HttpClient client = SwitchboardClient.CreateHttpClient(16, timeoutSeconds))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = tcp
                        ? RunnerSupport.NewTcpReport(context, "connect", stack, label, "raw sockets, one " + size + "-byte echo per new connection, the stub closes first")
                        : RunnerSupport.NewReport(context, "connect", stack, label, "raw sockets, one HTTP/1.1 request per new connection, Connection: close");
                    bool started = tcp
                        ? await RunnerSupport.StartTcpStackAsync(context, stack, client, report).ConfigureAwait(false)
                        : await RunnerSupport.StartStackAsync(context, stack, client, report).ConfigureAwait(false);
                    if (!started)
                    {
                        LoadRunner.AddHookNotes(report, stackOptions);
                    await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
                        return ExitCodes.Incomplete;
                    }

                    List<ArmEnum> arms = new List<ArmEnum> { ArmEnum.Switchboard };
                    if (proxyV2) arms.Add(ArmEnum.SwitchboardProxyV2);
                    if (direct) arms.Add(ArmEnum.Direct);
                    foreach (ArmEnum arm in arms)
                    {
                        IPEndPoint endpoint;
                        IConnectionExchange exchange;
                        if (tcp)
                        {
                            TopologyTcpListener tcpListener = arm == ArmEnum.SwitchboardProxyV2 ? stack.Topology.ProxyV2TcpListeners()[0] : stack.Topology.PlainTcpListeners()[0];
                            int tcpPort = arm == ArmEnum.Direct ? stack.Topology.TcpGroup(tcpListener.GroupId).Origins[0].Port : tcpListener.Port;
                            endpoint = new IPEndPoint(IPAddress.Loopback, tcpPort);
                            byte[]? preamble = stackOptions.InboundProxyV2 && arm == ArmEnum.Switchboard
                                ? TcpStubProtocol.BuildProxyV2Header(InboundProxySource, endpoint, tcpListener.Id)
                                : null;
                            exchange = new TcpEchoExchange(tcpListener.GroupId, size, preamble);
                        }
                        else
                        {
                            TopologyListener listener = stack.Topology.HttpListeners[0];
                            TopologyOrigin origin = stack.Topology.Group(listener.GroupId).Origins[0];
                            string query = StubProtocol.Query(StubProtocol.OpSmall, 0, 0, false);
                            int port = arm == ArmEnum.Switchboard ? listener.Port : origin.Port;
                            endpoint = new IPEndPoint(IPAddress.Loopback, port);
                            exchange = new HttpGetExchange(port, "/" + SwitchboardClient.ApiPrefix + "/connect" + query, listener.GroupId);
                        }
                        ConnectResult result = new ConnectResult { Arm = RunnerSupport.ArmName(arm), ParallelConcurrency = parallel };

                        // Warmup: a few connections so JIT and first-connection costs are not measured.
                        for (int i = 0; i < 20; i++)
                        {
                            using (ConnectionAttempt warm = await ConnectionAttempt.RunAsync(endpoint, exchange, false, 10000, context.Token).ConfigureAwait(false))
                            {
                            }
                        }

                        LatencyRecorder connect = new LatencyRecorder();
                        LatencyRecorder first = new LatencyRecorder();
                        Stopwatch sequential = Stopwatch.StartNew();
                        for (int i = 0; i < connections; i++)
                        {
                            using (ConnectionAttempt attempt = await ConnectionAttempt.RunAsync(endpoint, exchange, false, 10000, context.Token).ConfigureAwait(false))
                            {
                                if (attempt.Error == null)
                                {
                                    connect.Success(attempt.ConnectMs);
                                    first.Success(attempt.TotalMs);
                                }
                                else
                                {
                                    connect.Failure(attempt.Error);
                                    first.Failure(attempt.Error);
                                }
                            }
                        }
                        double sequentialSeconds = sequential.Elapsed.TotalSeconds;
                        result.ConnectMs = connect.Summarize(sequentialSeconds);
                        result.FirstRequestMs = first.Summarize(sequentialSeconds);

                        LatencyRecorder parallelRecorder = new LatencyRecorder();
                        double parallelSeconds = await RunParallelAsync(endpoint, exchange, parallel, duration, parallelRecorder, context.Token).ConfigureAwait(false);
                        result.Parallel = parallelRecorder.Summarize(parallelSeconds);

                        if (arm == ArmEnum.Switchboard && hold > 0 && stack.Server != null)
                            await MeasureHeldAsync(endpoint, exchange, hold, stack.Server, result, context.Token).ConfigureAwait(false);

                        report.Connect.Add(result);
                        Console.WriteLine(result.Arm + ": connect p50 " + MarkdownRenderer.F(result.ConnectMs.P50Ms, "0.000") + " ms, first request p50 "
                            + MarkdownRenderer.F(result.FirstRequestMs.P50Ms, "0.000") + " ms p99 " + MarkdownRenderer.F(result.FirstRequestMs.P99Ms, "0.000")
                            + " ms, parallel " + MarkdownRenderer.F(result.Parallel.PerSecond, "0") + " conn/s, errors " + (result.FirstRequestMs.Failed + result.Parallel.Failed)
                            + (result.HeldConnections > 0 ? ", " + MarkdownRenderer.F(result.ServerBytesPerConnection / 1024.0, "0.0") + " KiB per held connection" : ""));
                    }

                    report.Passed = report.Connect.All(c => c.FirstRequestMs.Failed == 0 && c.Parallel.Failed == 0 && c.HeldConnectionsOpen == c.HeldConnections);
                    if (tcp)
                    {
                        report.Notes.Add("Each new TCP connection reads the stub's greeting (which names the origin; the right group must answer), echoes " + size + " seeded bytes with ONCE, and waits for the stub to close first, so TIME_WAIT stays off the client's ports. First request is connect, greeting, and echo.");
                        report.Notes.Add("Arms: switchboard is the " + stack.Topology.PlainTcpListeners()[0].Id + " listener; switchboard-pp2 is " + BenchTopology.ProxyV2ListenerId
                            + ", whose endpoint writes a PROXY v2 header to the origin before the first relayed byte; direct is one stub of the plain group. The difference between the two Switchboard arms is the header's cost per connection.");
                        report.Notes.Add("Memory per held connection: server resident memory growth after opening the relayed connections (each left idle in ECHO mode after one round trip, so Switchboard holds a client socket, an origin socket, and two pump buffers), divided by the connections still open. Indicative: the runtime's heap growth is not linear.");
                        if (stackOptions.InboundProxyV2)
                            report.Notes.Add("Inbound PROXY v2 on (--inbound-proxy-v2): the switchboard arm writes a PROXY v2 header (client 192.0.2.10:40000) before reading the greeting on every new connection, and the listener requires it.");
                    }
                    else
                    {
                        report.Notes.Add("Each new connection sends one GET with Connection: close and waits for the server to close, so TIME_WAIT stays on the server side.");
                        report.Notes.Add("Memory per held connection: server resident memory growth after opening the connections (each with one completed keep-alive request), divided by the connections still open. Indicative: the runtime's heap growth is not linear.");
                    }
                    await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
                    return report.Incomplete ? ExitCodes.Incomplete : (report.Passed ? ExitCodes.Success : ExitCodes.Failure);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<double> RunParallelAsync(IPEndPoint endpoint, IConnectionExchange exchange, int workers, double seconds, LatencyRecorder recorder, CancellationToken token)
        {
            Stopwatch window = Stopwatch.StartNew();
            TimeSpan deadline = TimeSpan.FromSeconds(seconds);
            List<Task> tasks = new List<Task>();
            for (int w = 0; w < workers; w++)
            {
                tasks.Add(Task.Run(async () =>
                {
                    while (window.Elapsed < deadline && !token.IsCancellationRequested)
                    {
                        using (ConnectionAttempt attempt = await ConnectionAttempt.RunAsync(endpoint, exchange, false, 10000, token).ConfigureAwait(false))
                        {
                            if (attempt.Error == null) recorder.Success(attempt.TotalMs);
                            else recorder.Failure(attempt.Error);
                        }
                    }
                }, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            return window.Elapsed.TotalSeconds;
        }

        private static async Task MeasureHeldAsync(IPEndPoint endpoint, IConnectionExchange exchange, int count, ServerProcess server, ConnectResult result, CancellationToken token)
        {
            await Task.Delay(1000, token).ConfigureAwait(false);
            long before = server.ResidentBytes();
            List<ConnectionAttempt> held = new List<ConnectionAttempt>();
            try
            {
                const int batch = 50;
                for (int i = 0; i < count; i += batch)
                {
                    List<Task<ConnectionAttempt>> opening = new List<Task<ConnectionAttempt>>();
                    for (int j = i; j < Math.Min(count, i + batch); j++)
                        opening.Add(ConnectionAttempt.RunAsync(endpoint, exchange, true, 10000, token));
                    held.AddRange(await Task.WhenAll(opening).ConfigureAwait(false));
                }

                await Task.Delay(2000, token).ConfigureAwait(false);
                long after = server.ResidentBytes();
                int open = held.Count(h => h.Error == null);
                result.HeldConnections = count;
                result.HeldConnectionsOpen = open;
                result.ServerBytesPerConnection = open > 0 ? Math.Max(0, after - before) / (double)open : 0;
            }
            finally
            {
                foreach (ConnectionAttempt h in held) h.Dispose();
            }
        }

        #endregion
    }
}
