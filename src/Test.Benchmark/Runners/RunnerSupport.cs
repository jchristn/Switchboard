namespace Test.Benchmark.Runners
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Test.Benchmark.Reporting;
    using Test.Benchmark.Sut;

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
            Console.WriteLine("Starting " + stack.Topology.AllOrigins().Count + " stub origins and Switchboard ("
                + stack.Topology.HttpListeners.Count + " listeners from port " + stack.Options.PortBase + ")...");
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
        /// Write a report and print where it went.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="report">Report.</param>
        /// <param name="scrub">True to scrub the machine name.</param>
        /// <returns>Path of the JSON report. Never null.</returns>
        public static async Task<string> WriteAsync(BenchmarkContext context, BenchReport report, bool scrub)
        {
            if (scrub) ProvenanceCollector.Scrub(report.Provenance);
            string path = await ReportWriter.WriteAsync(context, report, context.Token).ConfigureAwait(false);
            Console.WriteLine("Report: " + context.Relative(path) + " (and .md)");
            if (report.Incomplete) Console.Error.WriteLine("Incomplete run: " + report.IncompleteReason + ". These results are not comparable.");
            return path;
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
