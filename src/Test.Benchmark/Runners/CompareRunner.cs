namespace Test.Benchmark.Runners
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Threading.Tasks;
    using Test.Benchmark.Reporting;

    /// <summary>
    /// <c>compare</c>: paired comparison of two reports of the same kind (<see cref="ReportComparer"/>). Prints the table,
    /// saves it as <c>{utc}-compare-{name}.md</c> and <c>.json</c> in the results folder, ends with a
    /// <c>RESULT: regression</c> or <c>RESULT: no regression</c> line, and exits 1 on regression.
    /// </summary>
    public class CompareRunner : ICommandRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name
        {
            get { return "compare"; }
        }

        /// <inheritdoc />
        public string Description
        {
            get { return "Paired diff of two reports; exit 1 on regression."; }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            BenchmarkArguments a = context.Arguments;
            string? baseline = a.GetString("baseline", null);
            string? candidate = a.GetString("candidate", null);
            double tolerance = a.GetDouble("latency-tolerance", 0);
            bool allowPartial = a.GetBool("allow-partial", false);
            bool forceLatency = a.GetBool("force-latency", false);
            string? name = a.GetString("name", null);
            if (!RunnerSupport.UsageOk(context)) return ExitCodes.Usage;
            if (String.IsNullOrEmpty(baseline) || String.IsNullOrEmpty(candidate))
            {
                Console.Error.WriteLine("Usage: compare --baseline <report.json> --candidate <report.json> [--latency-tolerance 0.2] [--allow-partial] [--force-latency] [--name n]");
                return ExitCodes.Usage;
            }

            ComparisonResult result = await CompareAndWriteAsync(context, Path.GetFullPath(baseline), Path.GetFullPath(candidate), tolerance, allowPartial, forceLatency, name)
                .ConfigureAwait(false);
            return result.Regression ? ExitCodes.Failure : ExitCodes.Success;
        }

        /// <summary>
        /// Compare two report files, print the result, and save it.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="baselinePath">Baseline JSON report.</param>
        /// <param name="candidatePath">Candidate JSON report.</param>
        /// <param name="latencyTolerance">Relative latency tolerance; 0 leaves latency ungated.</param>
        /// <param name="allowPartial">Accept mismatched item sets.</param>
        /// <param name="forceLatency">Gate latency across machines.</param>
        /// <param name="name">Output name, or null to use the candidate's kind and label.</param>
        /// <returns>Comparison. Never null.</returns>
        public static async Task<ComparisonResult> CompareAndWriteAsync(BenchmarkContext context, string baselinePath, string candidatePath, double latencyTolerance,
            bool allowPartial, bool forceLatency, string? name)
        {
            BenchReport baseline = await ReportWriter.ReadAsync(baselinePath, context.Token).ConfigureAwait(false);
            BenchReport candidate = await ReportWriter.ReadAsync(candidatePath, context.Token).ConfigureAwait(false);
            ComparisonResult result = ReportComparer.Compare(baseline, candidate, latencyTolerance, allowPartial, forceLatency);
            result.Baseline = context.Relative(baselinePath);
            result.Candidate = context.Relative(candidatePath);

            string markdown = ReportComparer.Render(result);
            Console.WriteLine(markdown);

            string outName = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-compare-"
                + (String.IsNullOrEmpty(name) ? candidate.Kind + (String.IsNullOrEmpty(candidate.Label) ? "" : "-" + candidate.Label) : name);
            Directory.CreateDirectory(context.ResultsDirectory);
            string basePath = Path.Combine(context.ResultsDirectory, outName);
            await File.WriteAllTextAsync(basePath + ".md", markdown, ReportWriter.Utf8, context.Token).ConfigureAwait(false);
            await File.WriteAllTextAsync(basePath + ".json", ReportWriter.ToJson(result), ReportWriter.Utf8, context.Token).ConfigureAwait(false);
            Console.WriteLine("Comparison: " + context.Relative(basePath) + ".md (and .json)");
            return result;
        }

        #endregion
    }
}
