namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
    using Test.Benchmark.Diagnostics;
    using Test.Benchmark.Load;
    using Test.Benchmark.Metrics;
    using Test.Benchmark.Reporting;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Sut;
    using Test.Benchmark.Topology;

    /// <summary>
    /// <c>load</c>: requests per second and latency percentiles per concurrency (closed loop) and per arrival rate (open
    /// loop), through Switchboard and straight to the stubs. Requests spread round robin over every listener's
    /// <c>/api/</c> route; every response is checked for status, route, and length, so a misroute under load is an error.
    /// Server memory is sampled throughout. With <c>--protocol tcp</c>, the same levels run as TCP echo round trips through
    /// the TCP listeners (and the PROXY v2 listener as its own arm) and straight to the TCP stubs.
    /// </summary>
    public class LoadRunner : ICommandRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name
        {
            get { return "load"; }
        }

        /// <inheritdoc />
        public string Description
        {
            get { return "Throughput and p50/p95/p99 latency, closed and open loop, with and without the proxy."; }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            BenchmarkArguments a = context.Arguments;
            StackOptions stackOptions = StackOptions.FromArguments(context);
            string protocol = RunnerSupport.Protocol(context, true);
            bool tcp = protocol == RunnerSupport.ProtocolTcp;
            bool ws = protocol == RunnerSupport.ProtocolWebSocket;
            string label = a.GetString("label", "") ?? "";
            List<int> concurrency = a.GetIntList("concurrency", "1,16,64");
            List<int> rates = a.GetIntList("rates", "1000,5000,10000");
            List<string> modes = RunnerSupport.Names(a.GetString("modes", ws ? "closed" : "closed,open"));
            if (ws && modes.Contains("open")) a.AddError("--protocol websocket runs closed loop only (--modes closed).");
            int size = a.GetInt("size", 1024, tcp || ws ? 1 : 0, 64 * 1024 * 1024);
            bool post = false;
            if (!tcp && !ws)
            {
                string method = (a.GetString("method", "GET") ?? "GET").ToUpperInvariant();
                if (method != "GET" && method != "POST") a.AddError("Option --method expects GET or POST, got '" + method + "'.");
                post = method == "POST";
            }
            double duration = a.GetDouble("duration", 10);
            double warmup = a.GetDouble("warmup", 5);
            int maxOutstanding = a.GetInt("max-outstanding", 10000, 1, 1000000);
            int connections = tcp || ws ? 0 : a.GetInt("connections", 1024, 1, 100000);
            bool proxyV2 = tcp && a.GetBool("proxy-v2", true);
            bool direct = a.GetBool("direct", true);
            bool diagnostics = !tcp && !ws && a.GetBool("diagnostics", true);
            bool scrub = a.GetBool("scrub", false);
            if (protocol.Length == 0 || !RunnerSupport.UsageOk(context)) return ExitCodes.Usage;

            BenchReport report;
            if (tcp) report = await ExecuteTcpAsync(context, stackOptions, label, concurrency, rates, modes, size, duration, warmup, maxOutstanding, direct, proxyV2).ConfigureAwait(false);
            else if (ws) report = await ExecuteWebSocketAsync(context, stackOptions, label, concurrency, size, duration, warmup, direct).ConfigureAwait(false);
            else report = await ExecuteAsync(context, stackOptions, label, concurrency, rates, modes, size, duration, warmup, maxOutstanding, connections, direct, diagnostics, post).ConfigureAwait(false);
            await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
            return report.Incomplete ? ExitCodes.Incomplete : (report.Passed ? ExitCodes.Success : ExitCodes.Failure);
        }

        /// <summary>
        /// Run the load levels and build the report (not written).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="stackOptions">Stack options.</param>
        /// <param name="label">Run label.</param>
        /// <param name="concurrency">Closed-loop worker counts.</param>
        /// <param name="rates">Open-loop arrival rates per second.</param>
        /// <param name="modes"><c>closed</c> and/or <c>open</c>.</param>
        /// <param name="size">Response body size in bytes.</param>
        /// <param name="duration">Measured seconds per level.</param>
        /// <param name="warmup">Untimed warmup seconds before each level.</param>
        /// <param name="maxOutstanding">Open-loop in-flight cap.</param>
        /// <param name="connections">HTTP client connection limit per host.</param>
        /// <param name="direct">True to run the reference arm.</param>
        /// <param name="diagnostics">True to watch every level second by second (<see cref="LevelMonitor"/>) and keep the
        /// evidence of a level with errors (<see cref="EvidenceWriter"/>).</param>
        /// <param name="post">True to POST a seeded body of <paramref name="size"/> bytes to the stub's echo operation
        /// (<c>--method POST</c>) instead of a GET download of that size.</param>
        /// <returns>Report. Never null.</returns>
        public static async Task<BenchReport> ExecuteAsync(BenchmarkContext context, StackOptions stackOptions, string label, List<int> concurrency, List<int> rates,
            List<string> modes, int size, double duration, double warmup, int maxOutstanding, int connections, bool direct, bool diagnostics, bool post = false)
        {
            const int timeoutSeconds = 30;
            using (HttpClient client = SwitchboardClient.CreateHttpClient(connections, timeoutSeconds))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = RunnerSupport.NewReport(context, "load", stack, label, SwitchboardClient.Describe(connections, timeoutSeconds));
                    if (!await RunnerSupport.StartStackAsync(context, stack, client, report).ConfigureAwait(false)) return report;

                    ServerProcess server = stack.Server!;
                    MemorySampler sampler = new MemorySampler(server.ResidentBytes, 200);
                    await using (sampler.ConfigureAwait(false))
                    {
                        sampler.Start();
                        List<ArmEnum> arms = new List<ArmEnum> { ArmEnum.Switchboard };
                        if (direct) arms.Add(ArmEnum.Direct);

                        foreach (ArmEnum arm in arms)
                        {
                            List<LoadTarget> targets = Targets(stack.Topology, arm, size, post);
                            if (modes.Contains("closed"))
                            {
                                foreach (int c in concurrency)
                                    report.Load.Add(await RunLevelAsync(context, client, targets, arm, "closed", c, duration, warmup, maxOutstanding, sampler, diagnostics ? stack : null, report).ConfigureAwait(false));
                            }
                            if (modes.Contains("open"))
                            {
                                foreach (int r in rates)
                                    report.Load.Add(await RunLevelAsync(context, client, targets, arm, "open", r, duration, warmup, maxOutstanding, sampler, diagnostics ? stack : null, report).ConfigureAwait(false));
                            }
                        }
                    }

                    report.Passed = report.Load.All(l => l.Summary.Failed == 0);
                    if (!stackOptions.KeepAlive)
                        report.Notes.Add("Gateway listeners ran with IO.EnableKeepAlive false (--keepalive false, the v6 behavior; the shipped default is true since v7): Switchboard answers every request with Connection: close, so each request through the proxy opens a new connection (the direct arm keeps connections alive). Long runs at high rates can exhaust the client's ephemeral ports (transport errors 'Can't assign requested address'); see IMPROVEMENTS.md.");
                    report.Notes.Add((post ? "POST of a seeded " + size + "-byte body to the stub's echo operation (the response is the same " + size + " bytes)" : "Response body " + size + " bytes")
                        + " per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).");
                    AddHookNotes(report, stackOptions);
                    report.Notes.Add("Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.");
                    report.Notes.Add("Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.");
                    if (diagnostics)
                        report.Notes.Add("Diagnostics on (--diagnostics): every level is watched second by second (the gateway's /_sb/health every 250 ms, analytics/live and origins/health every second, the stubs' health check arrivals, the harness's GC pauses, thread pool queue, and tick lag); a level with errors keeps its evidence in a folder named after this report and gets a timeline below.");
                    return report;
                }
            }
        }

        /// <summary>
        /// Targets for an arm: every listener's <c>/api/</c> route (through Switchboard) or every origin of those groups
        /// (direct).
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <param name="arm">Arm.</param>
        /// <param name="size">Response body size.</param>
        /// <param name="post">True for a POST of a seeded <paramref name="size"/>-byte body to the echo operation.</param>
        /// <returns>Targets. Never null.</returns>
        public static List<LoadTarget> Targets(BenchTopology topology, ArmEnum arm, int size, bool post = false)
        {
            string query = post ? StubProtocol.Query(StubProtocol.OpEcho, 0, 0, false) : StubProtocol.Query(StubProtocol.OpDownload, size, 1, false);
            byte[]? body = post ? PayloadGenerator.Generate(size, 1) : null;
            List<LoadTarget> targets = new List<LoadTarget>();
            foreach (TopologyListener listener in topology.HttpListeners)
            {
                if (arm == ArmEnum.Switchboard)
                {
                    targets.Add(new LoadTarget { Url = SwitchboardClient.ListenerUrl(listener, SwitchboardClient.ApiPrefix, "load", query), ExpectedGroup = listener.GroupId, ExpectedBytes = size, Body = body });
                }
                else
                {
                    foreach (TopologyOrigin origin in topology.Group(listener.GroupId).Origins)
                        targets.Add(new LoadTarget { Url = SwitchboardClient.DirectUrl(origin, SwitchboardClient.ApiPrefix, "load", query), ExpectedGroup = listener.GroupId, ExpectedBytes = size, Body = body });
                }
            }
            return targets;
        }

        /// <summary>
        /// Run TCP echo load levels (<see cref="TcpEchoDriver"/>) and build the report (not written). Arms: through
        /// Switchboard's plain TCP listeners, through the PROXY v2 listener (when <paramref name="proxyV2"/>), and straight
        /// to the plain listeners' stubs. One operation is a round trip of <paramref name="size"/> bytes on an open
        /// connection.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="stackOptions">Stack options.</param>
        /// <param name="label">Run label.</param>
        /// <param name="concurrency">Closed-loop worker counts (one connection each).</param>
        /// <param name="rates">Open-loop round trips per second.</param>
        /// <param name="modes"><c>closed</c> and/or <c>open</c>.</param>
        /// <param name="size">Bytes per round trip. Minimum 1.</param>
        /// <param name="duration">Measured seconds per level.</param>
        /// <param name="warmup">Untimed warmup seconds before each level.</param>
        /// <param name="maxOutstanding">Open-loop in-flight cap.</param>
        /// <param name="direct">True to run the reference arm.</param>
        /// <param name="proxyV2">True to run the PROXY v2 arm.</param>
        /// <returns>Report. Never null.</returns>
        public static async Task<BenchReport> ExecuteTcpAsync(BenchmarkContext context, StackOptions stackOptions, string label, List<int> concurrency, List<int> rates,
            List<string> modes, int size, double duration, double warmup, int maxOutstanding, bool direct, bool proxyV2)
        {
            using (HttpClient client = SwitchboardClient.CreateHttpClient(16, 30))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = RunnerSupport.NewTcpReport(context, "load", stack, label, "raw sockets, one connection per closed-loop worker, pooled connections in open loop");
                    if (!await RunnerSupport.StartTcpStackAsync(context, stack, client, report).ConfigureAwait(false)) return report;

                    ServerProcess server = stack.Server!;
                    MemorySampler sampler = new MemorySampler(server.ResidentBytes, 200);
                    await using (sampler.ConfigureAwait(false))
                    {
                        sampler.Start();
                        List<ArmEnum> arms = new List<ArmEnum> { ArmEnum.Switchboard };
                        if (proxyV2) arms.Add(ArmEnum.SwitchboardProxyV2);
                        if (direct) arms.Add(ArmEnum.Direct);

                        foreach (ArmEnum arm in arms)
                        {
                            List<TcpLoadTarget> targets = TcpTargets(stack.Topology, arm, stackOptions.InboundProxyV2);
                            if (modes.Contains("closed"))
                            {
                                foreach (int c in concurrency)
                                    report.Load.Add(await RunTcpLevelAsync(context, targets, arm, "closed", c, size, duration, warmup, maxOutstanding, sampler).ConfigureAwait(false));
                            }
                            if (modes.Contains("open"))
                            {
                                foreach (int r in rates)
                                    report.Load.Add(await RunTcpLevelAsync(context, targets, arm, "open", r, size, duration, warmup, maxOutstanding, sampler).ConfigureAwait(false));
                            }
                        }
                    }

                    report.Passed = report.Load.All(l => l.Summary.Failed == 0);
                    report.Notes.Add("TCP echo: one operation is a round trip of " + size + " seeded bytes on an open connection, checked byte for byte; Req/s is round trips per second. Closed loop holds one connection per worker; open loop draws connections from a pool and opens more as needed (connection setup then counts in that round trip's latency).");
                    report.Notes.Add("Arms: switchboard spreads over the plain TCP listeners (" + String.Join(", ", stack.Topology.PlainTcpListeners().Select(l => l.Id))
                        + "); switchboard-pp2 uses " + BenchTopology.ProxyV2ListenerId + ", whose endpoint sends a PROXY v2 header once per connection (its cost per round trip is near zero; the connect command shows it per connection); direct goes straight to the plain listeners' stubs.");
                    report.Notes.Add("Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.");
                    if (stackOptions.InboundProxyV2)
                        report.Notes.Add("Inbound PROXY v2 on (--inbound-proxy-v2): the plain TCP listeners require a PROXY v2 header from 127.0.0.1, and the switchboard arm writes one on every connection it opens (its source is the client socket).");
                    AddHookNotes(report, stackOptions);
                    return report;
                }
            }
        }

        /// <summary>
        /// Run WebSocket message round trips (<see cref="WebSocketEchoDriver"/>, closed loop) and build the report (not
        /// written). Arms: through Switchboard (one connection per worker on each listener's <c>/api/</c> route, spread over
        /// the listeners) and straight to the stubs of those groups. The dataset is the topology name with <c>-ws</c>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="stackOptions">Stack options.</param>
        /// <param name="label">Run label.</param>
        /// <param name="concurrency">Closed-loop worker counts (one connection each).</param>
        /// <param name="size">Message bytes. Minimum 1.</param>
        /// <param name="duration">Measured seconds per level.</param>
        /// <param name="warmup">Untimed warmup seconds before each level.</param>
        /// <param name="direct">True to run the reference arm.</param>
        /// <returns>Report. Never null.</returns>
        public static async Task<BenchReport> ExecuteWebSocketAsync(BenchmarkContext context, StackOptions stackOptions, string label, List<int> concurrency, int size,
            double duration, double warmup, bool direct)
        {
            using (HttpClient client = SwitchboardClient.CreateHttpClient(16, 30))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = RunnerSupport.NewReport(context, "load", stack, label, "System.Net.WebSockets.ClientWebSocket, one connection per closed-loop worker, keep-alive pings off");
                    report.Dataset = stack.Topology.Name + "-ws";
                    report.Provenance.Dataset = report.Dataset;
                    if (!await RunnerSupport.StartStackAsync(context, stack, client, report).ConfigureAwait(false)) return report;

                    ServerProcess server = stack.Server!;
                    MemorySampler sampler = new MemorySampler(server.ResidentBytes, 200);
                    await using (sampler.ConfigureAwait(false))
                    {
                        sampler.Start();
                        List<ArmEnum> arms = new List<ArmEnum> { ArmEnum.Switchboard };
                        if (direct) arms.Add(ArmEnum.Direct);
                        foreach (ArmEnum arm in arms)
                        {
                            List<WebSocketLoadTarget> targets = WebSocketTargets(stack.Topology, arm);
                            foreach (int c in concurrency)
                            {
                                string armName = RunnerSupport.ArmName(arm);
                                Console.Write(armName + " closed " + c + ": ");
                                LoadLevelResult result = new LoadLevelResult { Arm = armName, Mode = "closed", Level = c };
                                sampler.Reset();
                                if (warmup > 0) await WebSocketEchoDriver.RunClosedAsync(targets, c, warmup, size, new LatencyRecorder(), context.Token).ConfigureAwait(false);
                                result.ServerMemoryStartBytes = sampler.Sample();
                                LatencyRecorder recorder = new LatencyRecorder();
                                double seconds = await WebSocketEchoDriver.RunClosedAsync(targets, c, duration, size, recorder, context.Token).ConfigureAwait(false);
                                result.ServerMemoryPeakBytes = Math.Max(sampler.PeakBytes, sampler.Sample());
                                result.Summary = recorder.Summarize(seconds);
                                result.Errors = recorder.ErrorsByKind();
                                report.Load.Add(result);
                                Console.WriteLine(MarkdownRenderer.F(result.Summary.PerSecond, "0") + " round trips/s, p50 " + MarkdownRenderer.F(result.Summary.P50Ms, "0.000") + " ms, p95 "
                                    + MarkdownRenderer.F(result.Summary.P95Ms, "0.000") + " ms, p99 " + MarkdownRenderer.F(result.Summary.P99Ms, "0.000") + " ms, errors " + result.Summary.Failed);
                            }
                        }
                    }

                    report.Passed = report.Load.All(l => l.Summary.Failed == 0);
                    report.Notes.Add("WebSocket echo: one operation is a binary message of " + size + " seeded bytes sent on an open connection and echoed whole by the stub, checked byte for byte; Req/s is round trips per second. Each worker holds one connection (on listener i % listeners); opening it is not timed. The 101 must carry the expected group's X-Stub-Group header.");
                    report.Notes.Add("Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.");
                    AddHookNotes(report, stackOptions);
                    return report;
                }
            }
        }

        /// <summary>
        /// WebSocket targets for an arm: each listener's <c>/api/</c> route (through Switchboard) or every origin of those
        /// groups (direct).
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <param name="arm">Arm.</param>
        /// <returns>Targets. Never null.</returns>
        public static List<WebSocketLoadTarget> WebSocketTargets(BenchTopology topology, ArmEnum arm)
        {
            List<WebSocketLoadTarget> targets = new List<WebSocketLoadTarget>();
            foreach (TopologyListener listener in topology.HttpListeners)
            {
                if (arm == ArmEnum.Direct)
                {
                    foreach (TopologyOrigin origin in topology.Group(listener.GroupId).Origins)
                        targets.Add(new WebSocketLoadTarget { Url = WebSocketUrl(SwitchboardClient.DirectUrl(origin, SwitchboardClient.ApiPrefix, "ws", "")), ExpectedGroup = listener.GroupId });
                }
                else
                {
                    targets.Add(new WebSocketLoadTarget { Url = WebSocketUrl(SwitchboardClient.ListenerUrl(listener, SwitchboardClient.ApiPrefix, "ws", "")), ExpectedGroup = listener.GroupId });
                }
            }
            return targets;
        }

        /// <summary>
        /// Add the notes that say which hook arm ran (<c>--hooks</c>).
        /// </summary>
        /// <param name="report">Report.</param>
        /// <param name="stackOptions">Stack options.</param>
        public static void AddHookNotes(BenchReport report, StackOptions stackOptions)
        {
            ArgumentNullException.ThrowIfNull(report);
            ArgumentNullException.ThrowIfNull(stackOptions);
            if (!stackOptions.UsesBenchmarkHost) return;
            report.Notes.Add("Hook arm " + stackOptions.Hooks + " (--hooks): the server is Switchboard.BenchmarkHost, which embeds SwitchboardDaemon and assigns this arm's hooks in code before the listeners start (docs/BENCHMARKING.md, Hook overhead). Every hook does nothing; the run measures what Switchboard spends calling it.");
        }

        /// <summary>
        /// TCP targets for an arm.
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <param name="arm">Arm.</param>
        /// <param name="inboundProxyV2">True when the plain listeners require an inbound PROXY v2 header
        /// (<see cref="StackOptions.InboundProxyV2"/>): the <see cref="ArmEnum.Switchboard"/> targets then write one.</param>
        /// <returns>Targets. Never null.</returns>
        public static List<TcpLoadTarget> TcpTargets(BenchTopology topology, ArmEnum arm, bool inboundProxyV2 = false)
        {
            List<TcpLoadTarget> targets = new List<TcpLoadTarget>();
            List<TopologyTcpListener> listeners = arm == ArmEnum.SwitchboardProxyV2 ? topology.ProxyV2TcpListeners() : topology.PlainTcpListeners();
            foreach (TopologyTcpListener listener in listeners)
            {
                if (arm == ArmEnum.Direct)
                {
                    foreach (TopologyOrigin origin in topology.TcpGroup(listener.GroupId).Origins)
                        targets.Add(new TcpLoadTarget { Endpoint = new IPEndPoint(IPAddress.Loopback, origin.Port), ExpectedGroup = listener.GroupId });
                }
                else
                {
                    targets.Add(new TcpLoadTarget
                    {
                        Endpoint = new IPEndPoint(IPAddress.Loopback, listener.Port),
                        ExpectedGroup = listener.GroupId,
                        ProxyV2ListenerId = inboundProxyV2 && arm == ArmEnum.Switchboard ? listener.Id : null
                    });
                }
            }
            return targets;
        }

        #endregion

        #region Private-Methods

        private static Uri WebSocketUrl(string httpUrl)
        {
            return new Uri("ws" + httpUrl.Substring(4));
        }

        private static async Task<LoadLevelResult> RunLevelAsync(BenchmarkContext context, HttpClient client, List<LoadTarget> targets, ArmEnum arm, string mode, int level,
            double duration, double warmup, int maxOutstanding, MemorySampler sampler, BenchStack? monitored, BenchReport report)
        {
            string armName = arm == ArmEnum.Switchboard ? "switchboard" : "direct";
            Console.Write(armName + " " + mode + " " + level + ": ");

            LoadLevelResult result = new LoadLevelResult { Arm = armName, Mode = mode, Level = level };
            LevelMonitor? monitor = monitored != null ? new LevelMonitor(monitored, result.Key) : null;
            try
            {
                monitor?.Start();
                sampler.Reset();
                if (warmup > 0) await RunWindowAsync(client, targets, mode, level, warmup, maxOutstanding, new LatencyRecorder { Timeline = monitor }, context).ConfigureAwait(false);

                monitor?.MarkMeasured();
                result.ServerMemoryStartBytes = sampler.Sample();
                LatencyRecorder recorder = new LatencyRecorder { Timeline = monitor };
                double seconds = await RunWindowAsync(client, targets, mode, level, duration, maxOutstanding, recorder, context).ConfigureAwait(false);
                result.ServerMemoryPeakBytes = Math.Max(sampler.PeakBytes, sampler.Sample());
                result.Summary = recorder.Summarize(seconds);
                result.Errors = recorder.ErrorsByKind();

                Console.WriteLine(MarkdownRenderer.F(result.Summary.PerSecond, "0") + " req/s, p50 " + MarkdownRenderer.F(result.Summary.P50Ms, "0.000") + " ms, p95 "
                    + MarkdownRenderer.F(result.Summary.P95Ms, "0.000") + " ms, p99 " + MarkdownRenderer.F(result.Summary.P99Ms, "0.000") + " ms, errors " + result.Summary.Failed
                    + ", server peak " + MarkdownRenderer.MiB(result.ServerMemoryPeakBytes));

                if (monitor != null)
                {
                    LevelEvidence evidence = await monitor.StopAsync(context.Token).ConfigureAwait(false);
                    if (result.Summary.Failed > 0 || evidence.FirstErrorUtc.HasValue)
                    {
                        string dir = await EvidenceWriter.WriteAsync(context, ReportWriter.BaseName(report), result, evidence, monitored!.Server, context.Token).ConfigureAwait(false);
                        result.EvidenceDirectory = context.Relative(dir);
                        result.Timeline = TimelineBuilder.Window(evidence, 10, 5, 60);
                        result.Indicators = evidence.Indicators;
                        Console.WriteLine("Evidence: " + result.EvidenceDirectory);
                        foreach (string indicator in evidence.Indicators) Console.WriteLine("  " + indicator);
                    }
                }
            }
            finally
            {
                if (monitor != null) await monitor.DisposeAsync().ConfigureAwait(false);
            }
            return result;
        }

        private static async Task<LoadLevelResult> RunTcpLevelAsync(BenchmarkContext context, List<TcpLoadTarget> targets, ArmEnum arm, string mode, int level, int size,
            double duration, double warmup, int maxOutstanding, MemorySampler sampler)
        {
            string armName = RunnerSupport.ArmName(arm);
            Console.Write(armName + " " + mode + " " + level + ": ");

            LoadLevelResult result = new LoadLevelResult { Arm = armName, Mode = mode, Level = level };
            sampler.Reset();
            using (TcpConnectionPool pool = new TcpConnectionPool(targets, context.Token))
            {
                if (warmup > 0) await RunTcpWindowAsync(pool, targets, mode, level, size, warmup, maxOutstanding, new LatencyRecorder(), context).ConfigureAwait(false);

                result.ServerMemoryStartBytes = sampler.Sample();
                LatencyRecorder recorder = new LatencyRecorder();
                double seconds = await RunTcpWindowAsync(pool, targets, mode, level, size, duration, maxOutstanding, recorder, context).ConfigureAwait(false);
                result.ServerMemoryPeakBytes = Math.Max(sampler.PeakBytes, sampler.Sample());
                result.Summary = recorder.Summarize(seconds);
                result.Errors = recorder.ErrorsByKind();
            }

            Console.WriteLine(MarkdownRenderer.F(result.Summary.PerSecond, "0") + " round trips/s, p50 " + MarkdownRenderer.F(result.Summary.P50Ms, "0.000") + " ms, p95 "
                + MarkdownRenderer.F(result.Summary.P95Ms, "0.000") + " ms, p99 " + MarkdownRenderer.F(result.Summary.P99Ms, "0.000") + " ms, errors " + result.Summary.Failed
                + ", server peak " + MarkdownRenderer.MiB(result.ServerMemoryPeakBytes));
            return result;
        }

        private static Task<double> RunTcpWindowAsync(TcpConnectionPool pool, List<TcpLoadTarget> targets, string mode, int level, int size, double seconds, int maxOutstanding,
            LatencyRecorder recorder, BenchmarkContext context)
        {
            if (mode == "open") return TcpEchoDriver.RunOpenAsync(pool, targets.Count, level, seconds, size, maxOutstanding, recorder, context.Token);
            return TcpEchoDriver.RunClosedAsync(targets, level, seconds, size, recorder, context.Token);
        }

        private static Task<double> RunWindowAsync(HttpClient client, List<LoadTarget> targets, string mode, int level, double seconds, int maxOutstanding,
            LatencyRecorder recorder, BenchmarkContext context)
        {
            if (mode == "open") return OpenLoopDriver.RunAsync(client, targets, level, seconds, maxOutstanding, recorder, context.Token);
            return ClosedLoopDriver.RunAsync(client, targets, level, seconds, recorder, context.Token);
        }

        #endregion
    }
}
