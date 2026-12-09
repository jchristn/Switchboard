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
    /// <c>failover</c>: steady closed-loop load on one listener's route, one of the group's two origins stopped mid-run
    /// (its connections closed and its port refusing), then restarted. Measures client-visible errors, the time from the
    /// stop to the last error (failover time), latency while degraded, and the time until the restarted origin serves
    /// again (recovery). Runs once on a route with retries and once on a route without. With <c>--protocol tcp</c>, the
    /// same on a TCP listener, once with a new connection per operation (<c>connect</c>) and once with long-lived
    /// connections (<c>persistent</c>).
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
            string protocol = RunnerSupport.Protocol(context);
            bool tcp = protocol == RunnerSupport.ProtocolTcp;
            string label = a.GetString("label", "") ?? "";
            int concurrency = a.GetInt("concurrency", 8, 1, 1024);
            double steady = a.GetDouble("steady", 3);
            double stopped = a.GetDouble("stopped", 8);
            double recoveryTimeout = a.GetDouble("recovery-timeout", 60);
            List<string> scenarios = RunnerSupport.Names(a.GetString("scenarios", tcp ? "connect,persistent" : "retry,noretry"));
            int thinkMs = tcp ? a.GetInt("think-ms", 0, 0, 60000) : 0;
            bool scrub = a.GetBool("scrub", false);
            if (protocol.Length == 0 || !RunnerSupport.UsageOk(context) || !RunnerSupport.InboundProxyOk(stackOptions, "failover")) return ExitCodes.Usage;
            string[] known = tcp ? new string[] { "connect", "persistent" } : new string[] { "retry", "noretry" };
            foreach (string s in scenarios.Where(s => !known.Contains(s)))
            {
                Console.Error.WriteLine("Usage error: unknown " + protocol + " failover scenario '" + s + "' (expected " + String.Join(" or ", known) + ").");
                return ExitCodes.Usage;
            }
            if (tcp) return await RunTcpAsync(context, stackOptions, label, concurrency, steady, stopped, recoveryTimeout, scenarios, thinkMs, scrub).ConfigureAwait(false);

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

        private static Task<FailoverResult> RunScenarioAsync(HttpClient client, LoadTarget target, IStubOrigin victim, string scenario, int retries, int concurrency,
            double steady, double stopped, double recoveryTimeout, CancellationToken token)
        {
            return RunTimelineAsync(async (Stopwatch clock, Action<TimelineEntry> add, CancellationToken stop) =>
            {
                while (!stop.IsCancellationRequested)
                {
                    long start = Stopwatch.GetTimestamp();
                    LoadResponse response = await LoadRequest.ExecuteAsync(client, target, token).ConfigureAwait(false);
                    add(new TimelineEntry
                    {
                        AtMs = clock.Elapsed.TotalMilliseconds,
                        LatencyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                        Error = response.Error,
                        StubId = response.StubId,
                        Detail = response.Detail
                    });
                }
            }, null, victim, scenario, retries, concurrency, steady, stopped, recoveryTimeout, token);
        }

        private static async Task<int> RunTcpAsync(BenchmarkContext context, StackOptions stackOptions, string label, int concurrency, double steady, double stopped,
            double recoveryTimeout, List<string> scenarios, int thinkMs, bool scrub)
        {
            using (HttpClient client = SwitchboardClient.CreateHttpClient(16, 30))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = RunnerSupport.NewTcpReport(context, "failover", stack, label, "raw sockets");
                    if (!await RunnerSupport.StartTcpStackAsync(context, stack, client, report).ConfigureAwait(false))
                    {
                        await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
                        return ExitCodes.Incomplete;
                    }

                    TopologyTcpListener listener = stack.Topology.PlainTcpListeners()[0];
                    TopologyGroup group = stack.Topology.TcpGroup(listener.GroupId);
                    IStubOrigin victim = stack.Stubs.Get(group.Origins[0].Id);
                    TcpLoadTarget target = new TcpLoadTarget { Endpoint = new IPEndPoint(IPAddress.Loopback, listener.Port), ExpectedGroup = group.Id };

                    foreach (string scenario in scenarios)
                    {
                        string? notReady = await BenchStack.WaitForTcpOriginsAsync(listener, group, DateTime.UtcNow.AddSeconds(recoveryTimeout), context.Token).ConfigureAwait(false);
                        if (notReady != null)
                        {
                            report.Incomplete = true;
                            report.IncompleteReason = "Before scenario " + scenario + ": " + notReady;
                            break;
                        }

                        Func<Stopwatch, Action<TimelineEntry>, CancellationToken, Task> worker = scenario == "persistent"
                            ? (Stopwatch clock, Action<TimelineEntry> add, CancellationToken stop) => TcpPersistentWorkerAsync(target, clock, add, stop, thinkMs, context.Token)
                            : (Stopwatch clock, Action<TimelineEntry> add, CancellationToken stop) => TcpConnectWorkerAsync(target, clock, add, stop, thinkMs, context.Token);
                        FailoverResult result = await RunTimelineAsync(worker,
                            (Stopwatch clock, Action<TimelineEntry> add, CancellationToken stop) => TcpConnectWorkerAsync(target, clock, add, stop, 20, context.Token),
                            victim, scenario, 0, concurrency, steady, stopped, recoveryTimeout, context.Token).ConfigureAwait(false);
                        report.Failover.Add(result);
                        Console.WriteLine(scenario + ": " + result.ErrorsWhileStopped + " errors of " + (result.RequestsWhileStopped + result.ErrorsWhileStopped)
                            + " while stopped, failover " + MarkdownRenderer.F(result.FailoverMs, "0") + " ms, served by stopped origin " + result.ServedByStoppedOrigin
                            + ", recovery " + (result.RecoveryMs < 0 ? "not observed" : MarkdownRenderer.F(result.RecoveryMs, "0") + " ms"));
                    }

                    report.Passed = !report.Incomplete && report.Failover.All(f => f.ServedByStoppedOrigin == 0 && f.RecoveryMs >= 0);
                    report.Notes.Add("TCP failover on listener " + listener.Id + ": origin " + victim.Id + " is stopped (its open connections reset, its port refusing), then restarted. TCP endpoints fail over at connect time (the next origin is tried when a connect is refused), so MaxRetries does not apply and shows 0.");
                    report.Notes.Add("connect: each operation is a new connection with one echo (ONCE), so errors are connections in flight on the stopped origin. persistent: each worker holds one connection and echoes on it; a connection on the stopped origin breaks once (an error), and the worker reconnects.");
                    report.Notes.Add("Recovery is the time from the restart to the first new connection greeted by the restarted origin; a prober opens one connection every 20 ms after the restart, since persistent workers never reconnect on their own.");
                    if (thinkMs > 0) report.Notes.Add("Each worker paused " + thinkMs + " ms between operations (--think-ms).");
                    report.Notes.Add("Origins are health checked by TCP connect every 1000 ms with UnhealthyThreshold 2 and HealthyThreshold 2; passive ejection uses Switchboard's defaults.");
                    await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
                    return report.Incomplete ? ExitCodes.Incomplete : (report.Passed ? ExitCodes.Success : ExitCodes.Failure);
                }
            }
        }

        private static async Task TcpConnectWorkerAsync(TcpLoadTarget target, Stopwatch clock, Action<TimelineEntry> add, CancellationToken stop, int pauseMs, CancellationToken token)
        {
            byte[] payload = PayloadGenerator.Generate(64, 7);
            while (!stop.IsCancellationRequested)
            {
                long start = Stopwatch.GetTimestamp();
                string? stub = null;
                string? error;
                using (TcpStubConnection c = await TcpStubConnection.OpenAsync(target.Endpoint, null, 10000, token).ConfigureAwait(false))
                {
                    error = c.Error;
                    stub = c.Greeting?.OriginId;
                    if (error == null && !String.Equals(c.Greeting!.GroupId, target.ExpectedGroup, StringComparison.Ordinal)) error = "misroute";
                    if (error == null) error = await c.OnceAsync(payload, 10000).ConfigureAwait(false);
                }
                add(new TimelineEntry { AtMs = clock.Elapsed.TotalMilliseconds, LatencyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds, Error = error, StubId = stub });
                if (pauseMs > 0)
                {
                    try
                    {
                        await Task.Delay(pauseMs, stop).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }

        private static async Task TcpPersistentWorkerAsync(TcpLoadTarget target, Stopwatch clock, Action<TimelineEntry> add, CancellationToken stop, int pauseMs, CancellationToken token)
        {
            byte[] payload = PayloadGenerator.Generate(64, 7);
            byte[] scratch = new byte[payload.Length];
            TcpStubConnection? c = null;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    long start = Stopwatch.GetTimestamp();
                    if (c == null)
                    {
                        c = await TcpConnectionPool.OpenEchoAsync(target, token).ConfigureAwait(false);
                        if (c.Error != null)
                        {
                            add(new TimelineEntry { AtMs = clock.Elapsed.TotalMilliseconds, LatencyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds, Error = "connect-" + c.Error, StubId = c.Greeting?.OriginId });
                            c.Dispose();
                            c = null;
                            continue;
                        }
                        start = Stopwatch.GetTimestamp();
                    }

                    string? error = await c.RoundTripAsync(payload, scratch, 10000).ConfigureAwait(false);
                    add(new TimelineEntry { AtMs = clock.Elapsed.TotalMilliseconds, LatencyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds, Error = error, StubId = c.Greeting?.OriginId });
                    if (error != null)
                    {
                        c.Dispose();
                        c = null;
                    }
                    if (pauseMs > 0)
                    {
                        try
                        {
                            await Task.Delay(pauseMs, stop).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                    }
                }
            }
            finally
            {
                c?.Dispose();
            }
        }

        private static async Task<FailoverResult> RunTimelineAsync(Func<Stopwatch, Action<TimelineEntry>, CancellationToken, Task> worker,
            Func<Stopwatch, Action<TimelineEntry>, CancellationToken, Task>? prober, IStubOrigin victim, string scenario, int retries, int concurrency,
            double steady, double stopped, double recoveryTimeout, CancellationToken token)
        {
            List<TimelineEntry> timeline = new List<TimelineEntry>();
            object timelineLock = new object();
            Action<TimelineEntry> add = (TimelineEntry entry) =>
            {
                lock (timelineLock) timeline.Add(entry);
            };
            Stopwatch clock = Stopwatch.StartNew();
            using (CancellationTokenSource stopWorkers = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                List<Task> workers = new List<Task>();
                for (int w = 0; w < concurrency; w++)
                    workers.Add(Task.Run(() => worker(clock, add, stopWorkers.Token), CancellationToken.None));

                await Task.Delay(TimeSpan.FromSeconds(steady), token).ConfigureAwait(false);
                double stopAt = clock.Elapsed.TotalMilliseconds;
                await victim.StopAsync(token).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(stopped), token).ConfigureAwait(false);
                double restartAt = clock.Elapsed.TotalMilliseconds;
                await victim.StartAsync(token).ConfigureAwait(false);
                if (prober != null) workers.Add(Task.Run(() => prober(clock, add, stopWorkers.Token), CancellationToken.None));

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
