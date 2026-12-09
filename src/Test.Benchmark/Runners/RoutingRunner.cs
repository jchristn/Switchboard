namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
    using Test.Benchmark.Probes;
    using Test.Benchmark.Reporting;
    using Test.Benchmark.Sut;
    using Test.Benchmark.Topology;

    /// <summary>
    /// <c>routing</c>: the deterministic correctness command. Runs every probe (correct route per listener, negative
    /// routes, payload checksums for buffered and streamed bodies in both directions) through Switchboard and, as the
    /// reference arm, straight to the stubs. Any failed probe fails the run (exit 1). With <c>--protocol tcp</c>, the TCP
    /// probes (<see cref="TcpProbeSetBuilder"/>): greeting route, PROXY v2 header, echo, upload, and download integrity.
    /// </summary>
    public class RoutingRunner : ICommandRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name
        {
            get { return "routing"; }
        }

        /// <inheritdoc />
        public string Description
        {
            get { return "Correct-route rate across listeners and payload integrity, HTTP or TCP (deterministic; used by ci-gate)."; }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            StackOptions stackOptions = StackOptions.FromArguments(context);
            string protocol = RunnerSupport.Protocol(context);
            string label = context.Arguments.GetString("label", "") ?? "";
            int repeat = context.Arguments.GetInt("repeat", 2, 1, 100);
            bool direct = context.Arguments.GetBool("direct", true);
            bool scrub = context.Arguments.GetBool("scrub", false);
            if (protocol.Length == 0 || !RunnerSupport.UsageOk(context) || !RunnerSupport.InboundProxyOk(stackOptions, "routing")) return ExitCodes.Usage;

            BenchReport report = protocol == RunnerSupport.ProtocolTcp
                ? await ExecuteTcpAsync(context, stackOptions, label, repeat, direct).ConfigureAwait(false)
                : await ExecuteAsync(context, stackOptions, label, repeat, direct).ConfigureAwait(false);
            await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
            return report.Incomplete ? ExitCodes.Incomplete : (report.Passed ? ExitCodes.Success : ExitCodes.Failure);
        }

        /// <summary>
        /// Run the probes and build the report (not written).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="stackOptions">Stack options.</param>
        /// <param name="label">Run label.</param>
        /// <param name="repeat">Times each probe runs per arm (2 reaches both origins of a group).</param>
        /// <param name="direct">True to run the reference arm.</param>
        /// <returns>Report. Never null.</returns>
        public static async Task<BenchReport> ExecuteAsync(BenchmarkContext context, StackOptions stackOptions, string label, int repeat, bool direct)
        {
            const int maxConnections = 16;
            const int timeoutSeconds = 60;
            using (HttpClient client = SwitchboardClient.CreateHttpClient(maxConnections, timeoutSeconds))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = RunnerSupport.NewReport(context, "routing", stack, label, SwitchboardClient.Describe(maxConnections, timeoutSeconds));
                    if (!await RunnerSupport.StartStackAsync(context, stack, client, report).ConfigureAwait(false)) return report;

                    List<Probe> probes = ProbeSetBuilder.Build(stack.Topology);
                    Console.WriteLine("Running " + probes.Count + " probes x " + repeat + " repeats" + (direct ? " in two arms" : "") + "...");

                    List<ArmEnum> arms = new List<ArmEnum> { ArmEnum.Switchboard };
                    if (direct) arms.Add(ArmEnum.Direct);

                    foreach (ArmEnum arm in arms)
                    {
                        List<ProbeOutcome> outcomes = new List<ProbeOutcome>();
                        for (int r = 0; r < repeat; r++)
                        {
                            foreach (Probe probe in probes)
                            {
                                if (arm == ArmEnum.Direct && probe.Negative) continue;
                                outcomes.Add(await ProbeExecutor.RunAsync(client, stack.Topology, probe, arm, r, context.Token).ConfigureAwait(false));
                            }
                        }
                        report.Probes.AddRange(outcomes);
                        report.Routing.Add(Summarize(arm, outcomes, stack.Topology.AllOrigins().Count));
                    }

                    Finish(report);
                    LoadRunner.AddHookNotes(report, stackOptions);
                    return report;
                }
            }
        }

        /// <summary>
        /// Run the TCP probes (<see cref="TcpProbeSetBuilder"/>) through Switchboard's TCP listeners and, as the reference
        /// arm, straight to the TCP stubs, and build the report (not written). Its dataset is the topology name with
        /// <c>-tcp</c>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="stackOptions">Stack options.</param>
        /// <param name="label">Run label.</param>
        /// <param name="repeat">Times each probe runs per arm (2 reaches both origins of a group).</param>
        /// <param name="direct">True to run the reference arm.</param>
        /// <returns>Report. Never null.</returns>
        public static async Task<BenchReport> ExecuteTcpAsync(BenchmarkContext context, StackOptions stackOptions, string label, int repeat, bool direct)
        {
            using (HttpClient client = SwitchboardClient.CreateHttpClient(16, 30))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = RunnerSupport.NewTcpReport(context, "routing", stack, label, "raw sockets, one connection per probe");
                    if (!await RunnerSupport.StartTcpStackAsync(context, stack, client, report).ConfigureAwait(false)) return report;

                    List<Probe> probes = TcpProbeSetBuilder.Build(stack.Topology);
                    Console.WriteLine("Running " + probes.Count + " TCP probes x " + repeat + " repeats" + (direct ? " in two arms" : "") + "...");

                    List<ArmEnum> arms = new List<ArmEnum> { ArmEnum.Switchboard };
                    if (direct) arms.Add(ArmEnum.Direct);
                    foreach (ArmEnum arm in arms)
                    {
                        List<ProbeOutcome> outcomes = new List<ProbeOutcome>();
                        for (int r = 0; r < repeat; r++)
                        {
                            foreach (Probe probe in probes)
                            {
                                if (arm == ArmEnum.Direct && probe.Negative) continue;
                                outcomes.Add(await TcpProbeExecutor.RunAsync(stack.Topology, probe, arm, r, context.Token).ConfigureAwait(false));
                            }
                        }
                        report.Probes.AddRange(outcomes);
                        report.Routing.Add(Summarize(arm, outcomes, stack.Topology.AllTcpOrigins().Count));
                    }

                    Finish(report);
                    report.Notes.Add("Each probe opens its own connection. The stub's greeting names the origin a connection reached; payloads are seeded, and the harness computes every expected checksum and PROXY header itself.");
                    report.Notes.Add("The direct arm sends the PROXY v2 header itself to the " + BenchTopology.ProxyV2ListenerId + " stubs, which validates the stubs' header parser against the harness's own encoder.");
                    LoadRunner.AddHookNotes(report, stackOptions);
                    return report;
                }
            }
        }

        /// <summary>
        /// Summarize one arm's outcomes.
        /// </summary>
        /// <param name="arm">Arm.</param>
        /// <param name="outcomes">Outcomes.</param>
        /// <param name="originsExpected">Origins that should answer at least one probe.</param>
        /// <returns>Summary. Never null.</returns>
        public static RoutingArmSummary Summarize(ArmEnum arm, List<ProbeOutcome> outcomes, int originsExpected)
        {
            RoutingArmSummary s = new RoutingArmSummary();
            s.Arm = RunnerSupport.ArmName(arm);
            s.Executions = outcomes.Count;
            s.Passed = outcomes.Count(o => o.Passed);
            s.CorrectRouteRate = outcomes.Count > 0 ? (double)outcomes.Count(o => o.RouteCorrect) / outcomes.Count : 0;
            // Every payload probe is in the denominator, including ones that failed before a checksum could be taken.
            List<ProbeOutcome> checkedOutcomes = outcomes.Where(o => IsPayloadType(o.Type)).ToList();
            s.IntegrityChecked = checkedOutcomes.Count;
            s.IntegrityRate = checkedOutcomes.Count > 0 ? (double)checkedOutcomes.Count(o => o.IntegrityChecked && o.IntegrityCorrect) / checkedOutcomes.Count : 0;
            s.OriginsExpected = originsExpected;
            s.OriginsSeen = outcomes.Where(o => o.StubId != null).Select(o => o.StubId).Distinct().Count();

            foreach (ProbeOutcome o in outcomes)
            {
                Tally(s.ByType, o.Type, o.Passed);
                Tally(s.ByCategory, o.Category, o.Passed);
            }
            return s;
        }

        #endregion

        #region Private-Methods

        private static void Finish(BenchReport report)
        {
            report.Passed = report.Probes.All(p => p.Passed) && report.Routing.All(s => s.OriginsSeen == s.OriginsExpected);
            if (report.Routing.Any(s => s.OriginsSeen != s.OriginsExpected))
                report.Notes.Add("Not every origin answered a probe; raise --repeat or check load balancing.");
            report.Notes.Add("Negative probes run only through Switchboard; the direct arm has no routing to get wrong and validates the stubs and the checksum oracle.");

            foreach (RoutingArmSummary s in report.Routing)
            {
                Console.WriteLine(s.Arm + ": " + s.Passed + "/" + s.Executions + " passed, correct-route rate " + MarkdownRenderer.F(s.CorrectRouteRate, "0.0000")
                    + ", integrity rate " + MarkdownRenderer.F(s.IntegrityRate, "0.0000") + ", origins seen " + s.OriginsSeen + "/" + s.OriginsExpected);
            }
            foreach (ProbeOutcome failed in report.Probes.Where(p => !p.Passed).Take(10))
                Console.Error.WriteLine("FAILED " + failed.Arm + " " + failed.ProbeId + " #" + failed.Repeat + ": " + failed.Error);
        }

        private static bool IsPayloadType(string type)
        {
            return type.StartsWith("download", StringComparison.Ordinal) || type.StartsWith("upload", StringComparison.Ordinal)
                || type.StartsWith("echo", StringComparison.Ordinal);
        }

        private static void Tally(SortedDictionary<string, RateTally> map, string key, bool passed)
        {
            if (!map.TryGetValue(key, out RateTally? tally))
            {
                tally = new RateTally();
                map[key] = tally;
            }
            tally.Total++;
            if (passed) tally.Passed++;
        }

        #endregion
    }
}
