namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
    using Test.Benchmark.Client.ServerSettings;
    using Test.Benchmark.Load;
    using Test.Benchmark.Reporting;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Sut;
    using Test.Benchmark.Topology;

    /// <summary>
    /// <c>drain</c>: TCP origin draining. Holds connections open on both origins of a TCP endpoint (each pinging itself),
    /// runs a prober that opens a new connection every 20 ms, drains one origin through the management API, and checks
    /// that its held connections keep relaying until the endpoint's <c>DrainTimeoutMs</c> and then close, that the other
    /// origin's connections are untouched, and that no new connection reaches the drained origin. Then undrains it and
    /// measures how soon it takes new connections again.
    /// </summary>
    public class DrainRunner : ICommandRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name
        {
            get { return "drain"; }
        }

        /// <inheritdoc />
        public string Description
        {
            get { return "TCP: held connections finish within DrainTimeoutMs while new ones go elsewhere; recovery after undrain."; }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            BenchmarkArguments a = context.Arguments;
            StackOptions stackOptions = StackOptions.FromArguments(context);
            string label = a.GetString("label", "") ?? "";
            int held = a.GetInt("held", 20, 2, 1000);
            int pingMs = a.GetInt("ping-interval", 50, 1, 10000);
            double steady = a.GetDouble("steady", 1);
            int graceMs = a.GetInt("grace", 3000, 0, 600000);
            double recoveryTimeout = a.GetDouble("recovery-timeout", 30);
            bool scrub = a.GetBool("scrub", false);
            if (!RunnerSupport.UsageOk(context) || !RunnerSupport.InboundProxyOk(stackOptions, "drain")) return ExitCodes.Usage;

            using (HttpClient client = SwitchboardClient.CreateHttpClient(16, 30))
            {
                BenchStack stack = new BenchStack(stackOptions);
                await using (stack.ConfigureAwait(false))
                {
                    BenchReport report = RunnerSupport.NewTcpReport(context, "drain", stack, label, "raw sockets; management API over HttpClient");
                    if (!await RunnerSupport.StartTcpStackAsync(context, stack, client, report).ConfigureAwait(false))
                    {
                        await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
                        return ExitCodes.Incomplete;
                    }

                    TopologyTcpListener listener = stack.Topology.PlainTcpListeners()[0];
                    TopologyGroup group = stack.Topology.TcpGroup(listener.GroupId);
                    DrainResult? result = await RunScenarioAsync(context, client, stack, listener, group, held, pingMs, steady, graceMs, recoveryTimeout, report).ConfigureAwait(false);
                    if (result != null)
                    {
                        report.Drain.Add(result);
                        Console.WriteLine("drain " + result.DrainedOrigin + ": held " + result.HeldOnDrained + " / " + result.HeldOnOthers + ", closed early " + result.DrainedClosedEarly
                            + ", still open " + result.DrainedStillOpen + ", last close " + MarkdownRenderer.F(result.DrainedLastCloseMs, "0") + " ms (DrainTimeoutMs " + result.DrainTimeoutMs
                            + "), others closed " + result.OthersClosed + ", new connections to drained " + result.NewConnectionsToDrained + " of " + result.NewConnectionsDuringDrain
                            + ", new connection errors " + result.NewConnectionErrors + ", undrain recovery "
                            + (result.UndrainRecoveryMs < 0 ? "not observed" : MarkdownRenderer.F(result.UndrainRecoveryMs, "0") + " ms") + ": " + (result.Passed ? "passed" : "FAILED"));
                    }

                    report.Passed = !report.Incomplete && report.Drain.Count > 0 && report.Drain.All(d => d.Passed);
                    report.Notes.Add("Held connections ping every " + pingMs + " ms, so a close is seen up to one interval (plus the round trip) after it happens. Switchboard applies drain deadlines in a 200 ms sweep.");
                    report.Notes.Add("A connection counts as closed early when it ends before DrainTimeoutMs minus 50 ms after the drain call started. New connections count against the drained origin when they started more than 100 ms after the drain call returned.");
                    report.Notes.Add("The bench sets the endpoint's DrainTimeoutMs to " + stackOptions.TcpDrainTimeoutMs + " ms (--tcp-drain-timeout; shipped default 30000) to keep the run short.");
                    await RunnerSupport.WriteAsync(context, report, scrub).ConfigureAwait(false);
                    return report.Incomplete ? ExitCodes.Incomplete : (report.Passed ? ExitCodes.Success : ExitCodes.Failure);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<DrainResult?> RunScenarioAsync(BenchmarkContext context, HttpClient client, BenchStack stack, TopologyTcpListener listener, TopologyGroup group,
            int heldCount, int pingMs, double steady, int graceMs, double recoveryTimeout, BenchReport report)
        {
            CancellationToken token = context.Token;
            string victim = group.Origins[0].Id;
            TcpLoadTarget target = new TcpLoadTarget { Endpoint = new IPEndPoint(IPAddress.Loopback, listener.Port), ExpectedGroup = group.Id };
            DrainResult result = new DrainResult { Scenario = "tcp-drain", Listener = listener.Id, DrainedOrigin = victim, DrainTimeoutMs = stack.Options.TcpDrainTimeoutMs };

            List<HeldEchoConnection> held = new List<HeldEchoConnection>();
            List<TimelineEntry> probes = new List<TimelineEntry>();
            object probesLock = new object();
            Stopwatch clock = Stopwatch.StartNew();
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                List<Task> tasks = new List<Task>();
                try
                {
                    for (int i = 0; i < heldCount; i++)
                    {
                        TcpStubConnection c = await TcpConnectionPool.OpenEchoAsync(target, token).ConfigureAwait(false);
                        if (c.Error != null)
                        {
                            c.Dispose();
                            Incomplete(report, "Opening held connection " + i + " failed: " + c.Error);
                            return null;
                        }
                        held.Add(new HeldEchoConnection(c));
                    }
                    result.HeldOnDrained = held.Count(h => h.OriginId == victim);
                    result.HeldOnOthers = held.Count - result.HeldOnDrained;
                    if (result.HeldOnDrained == 0 || result.HeldOnOthers == 0)
                    {
                        Incomplete(report, "The held connections did not spread over the group (" + result.HeldOnDrained + " on " + victim + ", " + result.HeldOnOthers
                            + " on the others); round robin should alternate.");
                        return null;
                    }

                    foreach (HeldEchoConnection h in held) tasks.Add(Task.Run(() => h.PingAsync(clock, pingMs, stop.Token), CancellationToken.None));
                    tasks.Add(Task.Run(() => ProbeAsync(target, clock, probes, probesLock, stop.Token, token), CancellationToken.None));

                    await Task.Delay(TimeSpan.FromSeconds(steady), token).ConfigureAwait(false);
                    double drainCallAt = clock.Elapsed.TotalMilliseconds;
                    result.DrainStatus = await PostAsync(client, SwitchboardClient.OriginDrainUrl(stack.Topology, victim, true), token).ConfigureAwait(false);
                    double drainedAt = clock.Elapsed.TotalMilliseconds;
                    result.DrainCallMs = drainedAt - drainCallAt;

                    double waitUntil = drainCallAt + result.DrainTimeoutMs + graceMs;
                    while (clock.Elapsed.TotalMilliseconds < waitUntil && held.Any(h => h.OriginId == victim && h.ClosedAtMs < 0))
                        await Task.Delay(20, token).ConfigureAwait(false);

                    double undrainCallAt = clock.Elapsed.TotalMilliseconds;
                    result.UndrainStatus = await PostAsync(client, SwitchboardClient.OriginDrainUrl(stack.Topology, victim, false), token).ConfigureAwait(false);
                    double undrainedAt = clock.Elapsed.TotalMilliseconds;

                    double recoveryUntil = undrainedAt + recoveryTimeout * 1000;
                    while (clock.Elapsed.TotalMilliseconds < recoveryUntil)
                    {
                        TimelineEntry? back;
                        lock (probesLock) back = probes.FirstOrDefault(p => p.AtMs - p.LatencyMs >= undrainCallAt && p.Error == null && p.StubId == victim);
                        if (back != null)
                        {
                            result.UndrainRecoveryMs = Math.Max(0, back.AtMs - undrainedAt);
                            break;
                        }
                        await Task.Delay(20, token).ConfigureAwait(false);
                    }

                    stop.Cancel();
                    await Task.WhenAll(tasks).ConfigureAwait(false);

                    List<HeldEchoConnection> drained = held.Where(h => h.OriginId == victim).ToList();
                    List<HeldEchoConnection> others = held.Where(h => h.OriginId != victim).ToList();
                    result.DrainedRoundTripsDuringDrain = drained.Sum(h => h.SuccessAtMs.Count(t => t > drainedAt));
                    result.DrainedClosedEarly = drained.Count(h => h.ClosedAtMs >= 0 && h.ClosedAtMs < drainCallAt + result.DrainTimeoutMs - 50);
                    result.DrainedStillOpen = drained.Count(h => h.ClosedAtMs < 0 || h.ClosedAtMs > undrainCallAt);
                    List<double> closes = drained.Where(h => h.ClosedAtMs >= 0).Select(h => h.ClosedAtMs - drainedAt).ToList();
                    result.DrainedFirstCloseMs = closes.Count > 0 ? closes.Min() : -1;
                    result.DrainedLastCloseMs = closes.Count > 0 ? closes.Max() : -1;
                    foreach (IGrouping<string, HeldEchoConnection> g in drained.Where(h => h.CloseKind != null).GroupBy(h => h.CloseKind!))
                        result.DrainedCloseKinds[g.Key] = g.Count();
                    result.OthersClosed = others.Count(h => h.ClosedAtMs >= 0);

                    List<TimelineEntry> during;
                    lock (probesLock) during = probes.Where(p => p.AtMs - p.LatencyMs >= drainedAt && p.AtMs - p.LatencyMs < undrainCallAt).ToList();
                    result.NewConnectionsDuringDrain = during.Count;
                    result.NewConnectionErrors = during.Count(p => p.Error != null);
                    result.NewConnectionsToDrained = during.Count(p => p.StubId == victim && p.AtMs - p.LatencyMs > drainedAt + 100);
                    return result;
                }
                finally
                {
                    stop.Cancel();
                    try
                    {
                        await Task.WhenAll(tasks).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    foreach (HeldEchoConnection h in held) h.Dispose();
                }
            }
        }

        private static async Task ProbeAsync(TcpLoadTarget target, Stopwatch clock, List<TimelineEntry> probes, object probesLock, CancellationToken stop, CancellationToken token)
        {
            byte[] payload = PayloadGenerator.Generate(16, 11);
            while (!stop.IsCancellationRequested)
            {
                double startMs = clock.Elapsed.TotalMilliseconds;
                string? error;
                string? stub;
                using (TcpStubConnection c = await TcpStubConnection.OpenAsync(target.Endpoint, null, 10000, token).ConfigureAwait(false))
                {
                    error = c.Error;
                    stub = c.Greeting?.OriginId;
                    if (error == null) error = await c.OnceAsync(payload, 10000).ConfigureAwait(false);
                }
                double endMs = clock.Elapsed.TotalMilliseconds;
                lock (probesLock) probes.Add(new TimelineEntry { AtMs = endMs, LatencyMs = endMs - startMs, Error = error, StubId = stub });
                try
                {
                    await Task.Delay(20, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private static async Task<int> PostAsync(HttpClient client, string url, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, url))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServerManagementSection.BenchAdminToken);
                try
                {
                    using (HttpResponseMessage response = await client.SendAsync(request, token).ConfigureAwait(false))
                    {
                        return (int)response.StatusCode;
                    }
                }
                catch (HttpRequestException)
                {
                    return 0;
                }
            }
        }

        private static void Incomplete(BenchReport report, string reason)
        {
            report.Incomplete = true;
            report.IncompleteReason = reason;
            Console.Error.WriteLine("Incomplete: " + reason);
        }

        #endregion
    }
}
