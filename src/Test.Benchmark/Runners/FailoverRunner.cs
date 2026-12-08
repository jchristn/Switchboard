namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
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
    /// <c>failover</c>: steady closed-loop load on one listener's route, one of the group's two origins stopped mid-run
    /// (its connections closed and its port refusing), then restarted. Measures client-visible errors, the time from the
    /// stop to the last error (failover time), latency while degraded, and the time until the restarted origin serves
    /// again (recovery). Runs once on a route with retries and once on a route without.
    /// </summary>
    public class FailoverRunner : ICommandRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name
        {
            get { return "failover"; }
        }

        /// <inheritdoc />
        public string Description
        {
            get { return "Failover and recovery time when an origin stops mid-run."; }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            BenchmarkArguments a = context.Arguments;
            StackOptions stackOptions = StackOptions.FromArguments(context);
            string label = a.GetString("label", "") ?? "";
            int concurrency = a.GetInt("concurrency", 8, 1, 1024);
            double steady = a.GetDouble("steady", 3);
            double stopped = a.GetDouble("stopped", 8);
            double recoveryTimeout = a.GetDouble("recovery-timeout", 60);
            List<string> scenarios = RunnerSupport.Names(a.GetString("scenarios", "retry,noretry"));
            bool scrub = a.GetBool("scrub", false);
            if (!RunnerSupport.UsageOk(context)) return ExitCodes.Usage;

            const int timeoutSeconds = 30;
            using (HttpClient client = SwitchboardClient.CreateHttpClient(Math.Max(16, concurrency), timeoutSeconds))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = RunnerSupport.NewReport(context, "failover", stack, label, SwitchboardClient.Describe(Math.Max(16, concurrency), timeoutSeconds));
                    if (!await RunnerSupport.StartStackAsync(context, stack, client, report).ConfigureAwait(false))
                    {
                        await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
                        return ExitCodes.Incomplete;
                    }

                    TopologyListener listener = stack.Topology.HttpListeners[0];
                    TopologyGroup group = stack.Topology.Group(listener.GroupId);
                    IStubOrigin victim = stack.Stubs.Get(group.Origins[0].Id);

                    foreach (string scenario in scenarios)
                    {
                        string prefix = scenario == "noretry" ? SwitchboardClient.NoRetryPrefix : SwitchboardClient.ApiPrefix;
                        int retries = scenario == "noretry" ? 0 : stackOptions.MaxRetries;

                        string? notReady = await BenchStack.WaitForOriginsAsync(client, listener, prefix, group, DateTime.UtcNow.AddSeconds(recoveryTimeout), context.Token).ConfigureAwait(false);
                        if (notReady != null)
                        {
                            report.Incomplete = true;
                            report.IncompleteReason = "Before scenario " + scenario + ": " + notReady;
                            break;
                        }

                        LoadTarget target = new LoadTarget
                        {
                            Url = SwitchboardClient.ListenerUrl(listener, prefix, "failover", StubProtocol.Query(StubProtocol.OpSmall, 0, 0, false)),
                            ExpectedGroup = group.Id,
                            ExpectedBytes = StubProtocol.SmallBody.Length
                        };
                        FailoverResult result = await RunScenarioAsync(client, target, victim, scenario, retries, concurrency, steady, stopped, recoveryTimeout, context.Token)
                            .ConfigureAwait(false);
                        report.Failover.Add(result);
                        Console.WriteLine(scenario + ": " + result.ErrorsWhileStopped + " errors of " + (result.RequestsWhileStopped + result.ErrorsWhileStopped)
                            + " while stopped, failover " + MarkdownRenderer.F(result.FailoverMs, "0") + " ms, stopped p99 " + MarkdownRenderer.F(result.StoppedP99Ms, "0.000")
                            + " ms, recovery " + (result.RecoveryMs < 0 ? "not observed" : MarkdownRenderer.F(result.RecoveryMs, "0") + " ms"));
                    }

                    report.Passed = !report.Incomplete && report.Failover.All(f => f.ServedByStoppedOrigin == 0 && f.RecoveryMs >= 0);
                    report.Notes.Add("Origins are health checked every 1000 ms with UnhealthyThreshold 2 and HealthyThreshold 2; passive ejection uses Switchboard's defaults.");
                    report.Notes.Add("Errors while stopped are expected without retries; the scenario fails only if the stopped origin keeps serving or never comes back.");
                    if (!stackOptions.KeepAlive)
                        report.Notes.Add("Listener keep-alive was off (--keepalive false, the v6 behavior): every request opened a new connection, and transport errors 'Can't assign requested address' are client port exhaustion in the harness, not failover. Run without --keepalive false for failover numbers.");
                    await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
                    return report.Incomplete ? ExitCodes.Incomplete : (report.Passed ? ExitCodes.Success : ExitCodes.Failure);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<FailoverResult> RunScenarioAsync(HttpClient client, LoadTarget target, IStubOrigin victim, string scenario, int retries, int concurrency,
            double steady, double stopped, double recoveryTimeout, CancellationToken token)
        {
            List<TimelineEntry> timeline = new List<TimelineEntry>();
            object timelineLock = new object();
            Stopwatch clock = Stopwatch.StartNew();
            using (CancellationTokenSource stopWorkers = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                List<Task> workers = new List<Task>();
                for (int w = 0; w < concurrency; w++)
                {
                    workers.Add(Task.Run(async () =>
                    {
                        while (!stopWorkers.IsCancellationRequested)
                        {
                            long start = Stopwatch.GetTimestamp();
                            LoadResponse response = await LoadRequest.ExecuteAsync(client, target, token).ConfigureAwait(false);
                            TimelineEntry entry = new TimelineEntry
                            {
                                AtMs = clock.Elapsed.TotalMilliseconds,
                                LatencyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                                Error = response.Error,
                                StubId = response.StubId,
                                Detail = response.Detail
                            };
                            lock (timelineLock) timeline.Add(entry);
                        }
                    }, CancellationToken.None));
                }

                await Task.Delay(TimeSpan.FromSeconds(steady), token).ConfigureAwait(false);
                double stopAt = clock.Elapsed.TotalMilliseconds;
                await victim.StopAsync(token).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(stopped), token).ConfigureAwait(false);
                double restartAt = clock.Elapsed.TotalMilliseconds;
                await victim.StartAsync(token).ConfigureAwait(false);

                double recoveryMs = -1;
                Stopwatch recovery = Stopwatch.StartNew();
                while (recovery.Elapsed.TotalSeconds < recoveryTimeout && !token.IsCancellationRequested)
                {
                    lock (timelineLock)
                    {
                        TimelineEntry? back = timeline.FirstOrDefault(e => e.AtMs > restartAt && e.Error == null && e.StubId == victim.Id);
                        if (back != null) recoveryMs = back.AtMs - restartAt;
                    }
                    if (recoveryMs >= 0) break;
                    await Task.Delay(50, token).ConfigureAwait(false);
                }

                stopWorkers.Cancel();
                await Task.WhenAll(workers).ConfigureAwait(false);

                List<TimelineEntry> all;
                lock (timelineLock) all = new List<TimelineEntry>(timeline);

                List<TimelineEntry> before = all.Where(e => e.AtMs < stopAt).ToList();
                List<TimelineEntry> during = all.Where(e => e.AtMs >= stopAt && e.AtMs < restartAt).ToList();
                List<TimelineEntry> duringErrors = during.Where(e => e.Error != null).ToList();
                List<double> steadyLatencies = before.Where(e => e.Error == null).Select(e => e.LatencyMs).ToList();
                List<double> stoppedLatencies = during.Where(e => e.Error == null).Select(e => e.LatencyMs).ToList();
                LatencySummary steadySummary = LatencySummary.From(steadyLatencies, 0, steady);
                LatencySummary stoppedSummary = LatencySummary.From(stoppedLatencies, duringErrors.Count, stopped);

                FailoverResult result = new FailoverResult
                {
                    Scenario = scenario,
                    MaxRetries = retries,
                    Concurrency = concurrency,
                    StoppedOrigin = victim.Id,
                    RequestsBeforeStop = before.Count(e => e.Error == null),
                    RequestsWhileStopped = during.Count(e => e.Error == null),
                    ErrorsWhileStopped = duringErrors.Count,
                    FailoverMs = duringErrors.Count > 0 ? duringErrors.Max(e => e.AtMs) - stopAt : 0,
                    ServedByStoppedOrigin = during.Count(e => e.Error == null && e.StubId == victim.Id && e.AtMs > stopAt + 100),
                    SteadyP99Ms = steadySummary.P99Ms,
                    StoppedP99Ms = stoppedSummary.P99Ms,
                    StoppedMaxMs = stoppedSummary.MaxMs,
                    RecoveryMs = recoveryMs
                };
                foreach (IGrouping<string, TimelineEntry> g in duringErrors.GroupBy(e => e.Error!))
                    result.Errors[g.Key] = g.Count();
                foreach (TimelineEntry e in duringErrors.OrderBy(e => e.AtMs).Take(500))
                    result.ErrorTimeline.Add(MarkdownRenderer.F(e.AtMs - stopAt, "0") + " ms " + e.Error + (e.Detail != null ? ": " + e.Detail : ""));
                return result;
            }
        }

        #endregion
    }
}
