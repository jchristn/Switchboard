namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using Test.Benchmark.Client;
    using Test.Benchmark.Reporting;
    using Test.Benchmark.Sut;
    using Test.Benchmark.Topology;

    /// <summary>
    /// Helpers shared by the command runners.
    /// </summary>
    public static class RunnerSupport
    {
        #region Public-Methods

        /// <summary>
        /// Check the command line after a command has read its options: print parse errors and unknown options.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <returns>True when the command line is usable.</returns>
        public static bool UsageOk(BenchmarkContext context)
        {
            bool ok = true;
            foreach (string error in context.Arguments.Errors())
            {
                Console.Error.WriteLine("Usage error: " + error);
                ok = false;
            }
            foreach (string name in context.Arguments.UnusedOptions())
            {
                Console.Error.WriteLine("Usage error: unknown option --" + name + " for command " + context.Arguments.Command + ".");
                ok = false;
            }
            return ok;
        }

        /// <summary>
        /// Create a report with provenance for a run against a stack.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="kind">Report kind.</param>
        /// <param name="stack">Stack.</param>
        /// <param name="label">Run label.</param>
        /// <param name="httpClient">HTTP client description.</param>
        /// <returns>Report. Never null.</returns>
        public static BenchReport NewReport(BenchmarkContext context, string kind, BenchStack stack, string label, string httpClient)
        {
            BenchReport report = new BenchReport();
            report.Kind = kind;
            report.Dataset = stack.Topology.Name;
            report.Label = label;
            report.Provenance = ProvenanceCollector.Capture(context, stack.Options, stack.Topology.HttpListeners[0].BaseUrl,
                stack.Topology.Name, stack.Topology.Sha256(), httpClient);
            return report;
        }

        /// <summary>
        /// Start the stack and record readiness on the report. On failure the report is marked incomplete.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="stack">Stack.</param>
        /// <param name="client">HTTP client.</param>
        /// <param name="report">Report.</param>
        /// <returns>True when the stack is complete.</returns>
        public static async Task<bool> StartStackAsync(BenchmarkContext context, BenchStack stack, System.Net.Http.HttpClient client, BenchReport report)
        {
            Console.WriteLine("Starting " + stack.Topology.AllOrigins().Count + " HTTP and " + stack.Topology.AllTcpOrigins().Count + " TCP stub origins and Switchboard ("
                + stack.Topology.HttpListeners.Count + " HTTP and " + stack.Topology.TcpListeners.Count + " TCP listeners from port " + stack.Options.PortBase + ")...");
            bool ok = await stack.StartAsync(context, client, true, context.Token).ConfigureAwait(false);
            if (!ok)
            {
                report.Incomplete = true;
                report.IncompleteReason = stack.IncompleteReason;
                report.Passed = false;
                Console.Error.WriteLine("Incomplete: " + stack.IncompleteReason);
                return false;
            }
            report.ServerReadyMs = stack.ServerReadyMs;
            report.ServerIdleBytes = stack.Server != null ? stack.Server.ResidentBytes() : 0;
            Console.WriteLine("Stack ready in " + MarkdownRenderer.F(stack.ServerReadyMs, "0") + " ms; server memory " + MarkdownRenderer.MiB(report.ServerIdleBytes) + ".");
            return true;
        }

        /// <summary>
        /// Read <c>--protocol</c>: <c>http</c> (default) or <c>tcp</c>, and <c>websocket</c> where the command allows it.
        /// Anything else is a usage error.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="allowWebSocket">True when the command accepts <see cref="ProtocolWebSocket"/> (<c>load</c>).</param>
        /// <returns><see cref="ProtocolHttp"/>, <see cref="ProtocolTcp"/>, or <see cref="ProtocolWebSocket"/>; empty after a
        /// usage error. Never null.</returns>
        public static string Protocol(BenchmarkContext context, bool allowWebSocket = false)
        {
            string protocol = (context.Arguments.GetString("protocol", ProtocolHttp) ?? ProtocolHttp).ToLowerInvariant();
            if (protocol != ProtocolHttp && protocol != ProtocolTcp && !(allowWebSocket && protocol == ProtocolWebSocket))
            {
                Console.Error.WriteLine("Usage error: --protocol expects http or tcp" + (allowWebSocket ? " or websocket" : "") + ", got '" + protocol + "'.");
                return "";
            }
            return protocol;
        }

        /// <summary>
        /// The WebSocket protocol name for <c>--protocol</c> (<c>load</c> only).
        /// </summary>
        public const string ProtocolWebSocket = "websocket";

        /// <summary>
        /// Refuse <c>--inbound-proxy-v2</c> in a command that does not write PROXY headers on its TCP connections.
        /// </summary>
        /// <param name="stackOptions">Stack options.</param>
        /// <param name="command">Command name, for the message.</param>
        /// <returns>True when the options are usable.</returns>
        public static bool InboundProxyOk(StackOptions stackOptions, string command)
        {
            if (!stackOptions.InboundProxyV2) return true;
            Console.Error.WriteLine("Usage error: --inbound-proxy-v2 is supported by load and connect only, not " + command + ".");
            return false;
        }

        /// <summary>
        /// The HTTP protocol name for <c>--protocol</c>.
        /// </summary>
        public const string ProtocolHttp = "http";

        /// <summary>
        /// The TCP protocol name for <c>--protocol</c>.
        /// </summary>
        public const string ProtocolTcp = "tcp";

        /// <summary>
        /// Report name of an arm.
        /// </summary>
        /// <param name="arm">Arm.</param>
        /// <returns><c>switchboard</c>, <c>switchboard-pp2</c>, or <c>direct</c>. Never null.</returns>
        public static string ArmName(ArmEnum arm)
        {
            if (arm == ArmEnum.SwitchboardProxyV2) return "switchboard-pp2";
            return arm == ArmEnum.Switchboard ? "switchboard" : "direct";
        }

        /// <summary>
        /// Create a report with provenance for a TCP run. The dataset is the topology name with <c>-tcp</c>, so TCP
        /// reports and baselines never pair with HTTP ones.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="kind">Report kind.</param>
        /// <param name="stack">Stack (must have TCP listeners).</param>
        /// <param name="label">Run label.</param>
        /// <param name="client">Client description.</param>
        /// <returns>Report. Never null.</returns>
        public static BenchReport NewTcpReport(BenchmarkContext context, string kind, BenchStack stack, string label, string client)
        {
            BenchReport report = new BenchReport();
            report.Kind = kind;
            report.Dataset = TcpDatasetName(stack.Topology);
            report.Label = label;
            string sut = stack.Topology.TcpListeners.Count > 0 ? "tcp://127.0.0.1:" + stack.Topology.TcpListeners[0].Port : "(no TCP listeners)";
            report.Provenance = ProvenanceCollector.Capture(context, stack.Options, sut, report.Dataset, stack.Topology.Sha256(), client);
            return report;
        }

        /// <summary>
        /// Dataset name of TCP reports for a topology.
        /// </summary>
        /// <param name="topology">Topology.</param>
        /// <returns>Name. Never null.</returns>
        public static string TcpDatasetName(BenchTopology topology)
        {
            return topology.Name + "-tcp";
        }

        /// <summary>
        /// Start the stack, then wait for every TCP listener (<see cref="BenchStack.WaitForTcpAsync"/>). On failure the
        /// report is marked incomplete.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="stack">Stack.</param>
        /// <param name="client">HTTP client for the HTTP readiness checks.</param>
        /// <param name="report">Report.</param>
        /// <returns>True when the stack is complete.</returns>
        public static async Task<bool> StartTcpStackAsync(BenchmarkContext context, BenchStack stack, System.Net.Http.HttpClient client, BenchReport report)
        {
            if (stack.Topology.TcpListeners.Count == 0)
            {
                report.Incomplete = true;
                report.IncompleteReason = "The topology has no TCP listeners (--tcp-listeners 0).";
                Console.Error.WriteLine("Incomplete: " + report.IncompleteReason);
                return false;
            }
            if (!await StartStackAsync(context, stack, client, report).ConfigureAwait(false)) return false;
            string? missing = await stack.WaitForTcpAsync(context.Token).ConfigureAwait(false);
            if (missing != null)
            {
                report.Incomplete = true;
                report.IncompleteReason = missing;
                report.Passed = false;
                Console.Error.WriteLine("Incomplete: " + missing);
                return false;
            }
            Console.WriteLine("TCP listeners ready: " + String.Join(", ", stack.Topology.TcpListeners.Select(l => l.Id + " " + l.Port)) + ".");
            return true;
        }

        /// <summary>
        /// Write a report and print where it went.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="report">Report.</param>
        /// <param name="scrub">True to scrub the machine name.</param>
        /// <returns>Path of the JSON report. Never null.</returns>
        public static async Task<string> WriteAsync(BenchmarkContext context, BenchReport report, bool scrub)
        {
            if (scrub) ProvenanceCollector.Scrub(report.Provenance);
            MarkHostSuspensions(context, report);
            string path = await ReportWriter.WriteAsync(context, report, context.Token).ConfigureAwait(false);
            Console.WriteLine("Report: " + context.Relative(path) + " (and .md)");
            if (report.Incomplete) Console.Error.WriteLine("Incomplete run: " + report.IncompleteReason + ". These results are not comparable.");
            return path;
        }

        /// <summary>
        /// Mark the report incomplete when the machine slept or the harness was frozen after the report started
        /// (<see cref="HostSuspendMonitor"/>): latency and errors measured across such a window describe the
        /// machine, not Switchboard (a sleeping server's health checks time out and its origins go unhealthy at wake).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="report">Report.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static void MarkHostSuspensions(BenchmarkContext context, BenchReport report)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(report);
            List<HostSuspension> suspensions = context.Host.Since(report.Provenance.StartedUtc);
            if (suspensions.Count == 0) return;

            string windows = String.Join(", ", suspensions.Select(s => s.Describe()));
            report.Notes.Add("Host suspended during the run: " + windows + ". The harness did not run in these windows, nor the server when the machine slept (pmset -g log on macOS shows sleeps).");
            if (report.Incomplete) return;
            report.Incomplete = true;
            report.IncompleteReason = "the host was suspended during the run (" + windows + ")";
        }

        /// <summary>
        /// Parse a comma-separated list of names.
        /// </summary>
        /// <param name="raw">Raw text. Null is empty.</param>
        /// <returns>Lower-case names. Never null.</returns>
        public static List<string> Names(string? raw)
        {
            List<string> names = new List<string>();
            foreach (string part in (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                names.Add(part.ToLowerInvariant());
            return names;
        }

        #endregion
    }
}
