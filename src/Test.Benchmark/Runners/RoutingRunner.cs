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
    /// reference arm, straight to the stubs. Any failed probe fails the run (exit 1).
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
            get { return "Correct-route rate across listeners and payload integrity (deterministic; used by ci-gate)."; }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            StackOptions stackOptions = StackOptions.FromArguments(context);
            string label = context.Arguments.GetString("label", "") ?? "";
            int repeat = context.Arguments.GetInt("repeat", 2, 1, 100);
            bool direct = context.Arguments.GetBool("direct", true);
            bool scrub = context.Arguments.GetBool("scrub", false);
            if (!RunnerSupport.UsageOk(context)) return ExitCodes.Usage;

            BenchReport report = await ExecuteAsync(context, stackOptions, label, repeat, direct).ConfigureAwait(false);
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
                        report.Routing.Add(Summarize(arm, outcomes, stack.Topology));
                    }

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
                    return report;
                }
            }
        }

        /// <summary>
        /// Summarize one arm's outcomes.
        /// </summary>
        /// <param name="arm">Arm.</param>
        /// <param name="outcomes">Outcomes.</param>
        /// <param name="topology">Topology.</param>
        /// <returns>Summary. Never null.</returns>
        public static RoutingArmSummary Summarize(ArmEnum arm, List<ProbeOutcome> outcomes, BenchTopology topology)
        {
            RoutingArmSummary s = new RoutingArmSummary();
            s.Arm = arm == ArmEnum.Switchboard ? "switchboard" : "direct";
            s.Executions = outcomes.Count;
            s.Passed = outcomes.Count(o => o.Passed);
            s.CorrectRouteRate = outcomes.Count > 0 ? (double)outcomes.Count(o => o.RouteCorrect) / outcomes.Count : 0;
            // Every payload probe is in the denominator, including ones that failed before a checksum could be taken.
            List<ProbeOutcome> checkedOutcomes = outcomes.Where(o => IsPayloadType(o.Type)).ToList();
            s.IntegrityChecked = checkedOutcomes.Count;
            s.IntegrityRate = checkedOutcomes.Count > 0 ? (double)checkedOutcomes.Count(o => o.IntegrityChecked && o.IntegrityCorrect) / checkedOutcomes.Count : 0;
            s.OriginsExpected = topology.AllOrigins().Count;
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

        private static bool IsPayloadType(string type)
        {
            return type.StartsWith("download", StringComparison.Ordinal) || type.StartsWith("upload", StringComparison.Ordinal)
                || String.Equals(type, "echo", StringComparison.Ordinal);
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
