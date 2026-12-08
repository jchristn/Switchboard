namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading.Tasks;
    using Test.Benchmark.Reporting;
    using Test.Benchmark.Sut;
    using Test.Benchmark.Topology;

    /// <summary>
    /// <c>gate</c>: what <c>benchmarks/ci-gate.sh</c> runs. The deterministic subset (the <c>routing</c> command: correct
    /// routes across listeners and payload integrity) compared against the committed baseline in
    /// <c>benchmarks/baselines/</c>; any failed probe fails the gate. With <c>--latency-tolerance</c>, also a short
    /// closed-loop load run compared against a baseline from this machine kept in <c>benchmarks/.run/baselines/</c>
    /// (never committed). <c>--update</c> writes new baselines instead of comparing.
    /// </summary>
    public class GateRunner : ICommandRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name
        {
            get { return "gate"; }
        }

        /// <inheritdoc />
        public string Description
        {
            get { return "CI gate: routing and integrity against the committed baseline; optional same-machine latency check."; }
        }

        /// <summary>
        /// Label of every report the gate writes.
        /// </summary>
        public const string GateLabel = "gate";

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            BenchmarkArguments a = context.Arguments;
            StackOptions stackOptions = StackOptions.FromArguments(context);
            bool update = a.GetBool("update", false);
            double latencyTolerance = a.GetDouble("latency-tolerance", 0);
            int repeat = a.GetInt("repeat", 2, 1, 100);
            if (!RunnerSupport.UsageOk(context)) return ExitCodes.Usage;

            CleanPreviousGateOutputs(context);

            string committedBase = Path.Combine(context.BaselinesDirectory, "routing-" + BenchTopology.Build(stackOptions.Listeners, stackOptions.OriginsPerGroup, stackOptions.PortBase).Name);
            BenchReport routing = await RoutingRunner.ExecuteAsync(context, stackOptions, GateLabel, repeat, true).ConfigureAwait(false);
            string routingPath = await RunnerSupport.WriteAsync(context, routing, false).ConfigureAwait(false);
            if (routing.Incomplete) return Finish(ExitCodes.Incomplete);

            int exit = ExitCodes.Success;
            if (update)
            {
                if (!routing.Passed)
                {
                    Console.Error.WriteLine("Not updating the baseline: the routing run failed. Fix the failures first.");
                    return Finish(ExitCodes.Failure);
                }
                ProvenanceCollector.Scrub(routing.Provenance);
                await ReportWriter.WriteToAsync(context, routing, committedBase, context.Token).ConfigureAwait(false);
                Console.WriteLine("Baseline written: " + context.Relative(committedBase) + ".json (commit it with the reason in the message)");
            }
            else if (!File.Exists(committedBase + ".json"))
            {
                Console.Error.WriteLine("No committed baseline at " + context.Relative(committedBase) + ".json. Run ci-gate --update and commit it.");
                exit = ExitCodes.Failure;
            }
            else
            {
                ComparisonResult cmp = await CompareRunner.CompareAndWriteAsync(context, committedBase + ".json", routingPath, 0, false, false, "routing-" + GateLabel)
                    .ConfigureAwait(false);
                if (cmp.Regression) exit = ExitCodes.Failure;
            }

            if (latencyTolerance > 0 || (update && a.Has("latency-tolerance")))
            {
                int latencyExit = await LatencyGateAsync(context, stackOptions, update, latencyTolerance).ConfigureAwait(false);
                if (latencyExit != ExitCodes.Success && exit == ExitCodes.Success) exit = latencyExit;
            }

            return Finish(exit);
        }

        #endregion

        #region Private-Methods

        private static async Task<int> LatencyGateAsync(BenchmarkContext context, StackOptions stackOptions, bool update, double tolerance)
        {
            string localBase = Path.Combine(context.RunDirectory, "baselines", "load-" + GateLabel);
            BenchReport load = await LoadRunner.ExecuteAsync(context, stackOptions, GateLabel, new List<int> { 16 }, new List<int>(), new List<string> { "closed" },
                1024, 5, 2, 10000, 1024, true).ConfigureAwait(false);
            string loadPath = await RunnerSupport.WriteAsync(context, load, false).ConfigureAwait(false);
            if (load.Incomplete) return ExitCodes.Incomplete;

            if (update)
            {
                await ReportWriter.WriteToAsync(context, load, localBase, context.Token).ConfigureAwait(false);
                Console.WriteLine("Local latency baseline written: " + context.Relative(localBase) + ".json (this machine only; not committed)");
                return load.Passed ? ExitCodes.Success : ExitCodes.Failure;
            }
            if (!File.Exists(localBase + ".json"))
            {
                Console.Error.WriteLine("No latency baseline for this machine at " + context.Relative(localBase) + ".json. Run ci-gate --update --latency-tolerance "
                    + tolerance + " first. Latency is only compared against a baseline from the same machine.");
                return ExitCodes.Failure;
            }
            ComparisonResult cmp = await CompareRunner.CompareAndWriteAsync(context, localBase + ".json", loadPath, tolerance, false, false, "load-" + GateLabel)
                .ConfigureAwait(false);
            return cmp.Regression ? ExitCodes.Failure : ExitCodes.Success;
        }

        private static void CleanPreviousGateOutputs(BenchmarkContext context)
        {
            if (!Directory.Exists(context.ResultsDirectory)) return;
            foreach (string pattern in new string[] { "*-" + GateLabel + ".json", "*-" + GateLabel + ".md" })
            {
                foreach (string file in Directory.GetFiles(context.ResultsDirectory, pattern)) File.Delete(file);
            }
        }

        private static int Finish(int exit)
        {
            Console.WriteLine("GATE: " + (exit == ExitCodes.Success ? "passed" : (exit == ExitCodes.Incomplete ? "incomplete" : "FAILED")));
            return exit;
        }

        #endregion
    }
}
