namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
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
    /// Server memory is sampled throughout.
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
            string label = a.GetString("label", "") ?? "";
            List<int> concurrency = a.GetIntList("concurrency", "1,16,64");
            List<int> rates = a.GetIntList("rates", "1000,5000,10000");
            List<string> modes = RunnerSupport.Names(a.GetString("modes", "closed,open"));
            int size = a.GetInt("size", 1024, 0, 64 * 1024 * 1024);
            double duration = a.GetDouble("duration", 10);
            double warmup = a.GetDouble("warmup", 5);
            int maxOutstanding = a.GetInt("max-outstanding", 10000, 1, 1000000);
            int connections = a.GetInt("connections", 1024, 1, 100000);
            bool direct = a.GetBool("direct", true);
            bool scrub = a.GetBool("scrub", false);
            if (!RunnerSupport.UsageOk(context)) return ExitCodes.Usage;

            BenchReport report = await ExecuteAsync(context, stackOptions, label, concurrency, rates, modes, size, duration, warmup, maxOutstanding, connections, direct)
                .ConfigureAwait(false);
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
        /// <returns>Report. Never null.</returns>
        public static async Task<BenchReport> ExecuteAsync(BenchmarkContext context, StackOptions stackOptions, string label, List<int> concurrency, List<int> rates,
            List<string> modes, int size, double duration, double warmup, int maxOutstanding, int connections, bool direct)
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
                            List<LoadTarget> targets = Targets(stack.Topology, arm, size);
                            if (modes.Contains("closed"))
                            {
                                foreach (int c in concurrency)
                                    report.Load.Add(await RunLevelAsync(context, client, targets, arm, "closed", c, duration, warmup, maxOutstanding, sampler).ConfigureAwait(false));
                            }
                            if (modes.Contains("open"))
                            {
                                foreach (int r in rates)
                                    report.Load.Add(await RunLevelAsync(context, client, targets, arm, "open", r, duration, warmup, maxOutstanding, sampler).ConfigureAwait(false));
                            }
                        }
                    }

                    report.Passed = report.Load.All(l => l.Summary.Failed == 0);
                    if (!stackOptions.KeepAlive)
                        report.Notes.Add("Gateway listeners ran with IO.EnableKeepAlive false (--keepalive false, the v6 behavior; the shipped default is true since v7): Switchboard answers every request with Connection: close, so each request through the proxy opens a new connection (the direct arm keeps connections alive). Long runs at high rates can exhaust the client's ephemeral ports (transport errors 'Can't assign requested address'); see IMPROVEMENTS.md.");
                    report.Notes.Add("Response body " + size + " bytes per request, spread round robin over every listener's /api/ route (direct arm: over every origin of those groups).");
                    report.Notes.Add("Server memory is the Switchboard process's resident set; the direct arm's columns show the idle server for reference.");
                    report.Notes.Add("Harness, stubs, and Switchboard share the machine; the direct arm carries the same harness and stub cost, so the difference between arms is the proxy's.");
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
        /// <returns>Targets. Never null.</returns>
        public static List<LoadTarget> Targets(BenchTopology topology, ArmEnum arm, int size)
        {
            string query = StubProtocol.Query(StubProtocol.OpDownload, size, 1, false);
            List<LoadTarget> targets = new List<LoadTarget>();
            foreach (TopologyListener listener in topology.HttpListeners)
            {
                if (arm == ArmEnum.Switchboard)
                {
                    targets.Add(new LoadTarget { Url = SwitchboardClient.ListenerUrl(listener, SwitchboardClient.ApiPrefix, "load", query), ExpectedGroup = listener.GroupId, ExpectedBytes = size });
                }
                else
                {
                    foreach (TopologyOrigin origin in topology.Group(listener.GroupId).Origins)
                        targets.Add(new LoadTarget { Url = SwitchboardClient.DirectUrl(origin, SwitchboardClient.ApiPrefix, "load", query), ExpectedGroup = listener.GroupId, ExpectedBytes = size });
                }
            }
            return targets;
        }

        #endregion

        #region Private-Methods

        private static async Task<LoadLevelResult> RunLevelAsync(BenchmarkContext context, HttpClient client, List<LoadTarget> targets, ArmEnum arm, string mode, int level,
            double duration, double warmup, int maxOutstanding, MemorySampler sampler)
        {
            string armName = arm == ArmEnum.Switchboard ? "switchboard" : "direct";
            Console.Write(armName + " " + mode + " " + level + ": ");

            LoadLevelResult result = new LoadLevelResult { Arm = armName, Mode = mode, Level = level };
            sampler.Reset();
            if (warmup > 0) await RunWindowAsync(client, targets, mode, level, warmup, maxOutstanding, new LatencyRecorder(), context).ConfigureAwait(false);

            result.ServerMemoryStartBytes = sampler.Sample();
            LatencyRecorder recorder = new LatencyRecorder();
            double seconds = await RunWindowAsync(client, targets, mode, level, duration, maxOutstanding, recorder, context).ConfigureAwait(false);
            result.ServerMemoryPeakBytes = Math.Max(sampler.PeakBytes, sampler.Sample());
            result.Summary = recorder.Summarize(seconds);
            result.Errors = recorder.ErrorsByKind();

            Console.WriteLine(MarkdownRenderer.F(result.Summary.PerSecond, "0") + " req/s, p50 " + MarkdownRenderer.F(result.Summary.P50Ms, "0.000") + " ms, p95 "
                + MarkdownRenderer.F(result.Summary.P95Ms, "0.000") + " ms, p99 " + MarkdownRenderer.F(result.Summary.P99Ms, "0.000") + " ms, errors " + result.Summary.Failed
                + ", server peak " + MarkdownRenderer.MiB(result.ServerMemoryPeakBytes));
            return result;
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
