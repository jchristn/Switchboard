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
    /// routes across listeners and payload integrity, for HTTP and then for TCP) compared against the committed baselines
    /// in <c>benchmarks/baselines/</c> (<c>routing-multilistener</c> and <c>routing-multilistener-tcp</c>); any failed probe
    /// fails the gate. <c>--tcp-listeners 0</c> skips the TCP part. With <c>--latency-tolerance</c>, also a short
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
            get { return "CI gate: HTTP and TCP routing and integrity against the committed baselines; optional same-machine latency check."; }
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

            BenchTopology topology = BenchTopology.Build(stackOptions.Listeners, stackOptions.OriginsPerGroup, stackOptions.PortBase, stackOptions.TcpListeners);
            string httpBase = Path.Combine(context.BaselinesDirectory, "routing-" + topology.Name);
            BenchReport routing = await RoutingRunner.ExecuteAsync(context, stackOptions, GateLabel, repeat, true).ConfigureAwait(false);
            int exit = await CheckRoutingAsync(context, routing, httpBase, update, "routing-" + GateLabel).ConfigureAwait(false);
            if (exit == ExitCodes.Incomplete) return Finish(exit);

            if (topology.TcpListeners.Count > 0)
            {
                string tcpBase = Path.Combine(context.BaselinesDirectory, "routing-" + RunnerSupport.TcpDatasetName(topology));
                BenchReport tcpRouting = await RoutingRunner.ExecuteTcpAsync(context, stackOptions, GateLabel, repeat, true).ConfigureAwait(false);
                int tcpExit = await CheckRoutingAsync(context, tcpRouting, tcpBase, update, "routing-tcp-" + GateLabel).ConfigureAwait(false);
                if (tcpExit == ExitCodes.Incomplete) return Finish(tcpExit);
                if (tcpExit != ExitCodes.Success) exit = tcpExit;
            }
            else
            {
                Console.WriteLine("TCP routing skipped: --tcp-listeners 0.");
            }
            if (exit != ExitCodes.Success && update) return Finish(exit);

            if (latencyTolerance > 0 || (update && a.Has("latency-tolerance")))
            {
                int latencyExit = await LatencyGateAsync(context, stackOptions, update, latencyTolerance).ConfigureAwait(false);
                if (latencyExit != ExitCodes.Success && exit == ExitCodes.Success) exit = latencyExit;
            }

            return Finish(exit);
        }

        #endregion

        #region Private-Methods

        private static async Task<int> CheckRoutingAsync(BenchmarkContext context, BenchReport routing, string committedBase, bool update, string compareName)
        {
            string routingPath = await RunnerSupport.WriteAsync(context, routing, false).ConfigureAwait(false);
            if (routing.Incomplete) return ExitCodes.Incomplete;

            if (update)
            {
                if (!routing.Passed)
                {
                    Console.Error.WriteLine("Not updating " + context.Relative(committedBase) + ".json: the routing run failed. Fix the failures first.");
                    return ExitCodes.Failure;
                }
                ProvenanceCollector.Scrub(routing.Provenance);
                await ReportWriter.WriteToAsync(context, routing, committedBase, context.Token).ConfigureAwait(false);
                Console.WriteLine("Baseline written: " + context.Relative(committedBase) + ".json (commit it with the reason in the message)");
                return ExitCodes.Success;
            }
            if (!File.Exists(committedBase + ".json"))
            {
                Console.Error.WriteLine("No committed baseline at " + context.Relative(committedBase) + ".json. Run ci-gate --update and commit it.");
                return ExitCodes.Failure;
            }

            ComparisonResult cmp = await CompareRunner.CompareAndWriteAsync(context, committedBase + ".json", routingPath, 0, false, false, compareName).ConfigureAwait(false);
            return cmp.Regression ? ExitCodes.Failure : ExitCodes.Success;
        }

        private static async Task<int> LatencyGateAsync(BenchmarkContext context, StackOptions stackOptions, bool update, double tolerance)
        {
            string localBase = Path.Combine(context.RunDirectory, "baselines", "load-" + GateLabel);
            BenchReport load = await LoadRunner.ExecuteAsync(context, stackOptions, GateLabel, new List<int> { 16 }, new List<int>(), new List<string> { "closed" },
                1024, 5, 2, 10000, 1024, true, true).ConfigureAwait(false);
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
