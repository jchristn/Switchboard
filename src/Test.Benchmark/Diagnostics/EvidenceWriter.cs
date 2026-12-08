namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Reporting;
    using Test.Benchmark.Sut;

    /// <summary>
    /// Keeps the evidence of a load level that had errors in <c>benchmarks/results/{run}/failed-{arm}-{mode}-{level}/</c>:
    /// <list type="bullet">
    /// <item><c>timeline.json</c>: every second of the level, the health checks per origin per second, every health check
    /// arrival at the stubs and every result the gateway recorded, and the indicators;</item>
    /// <item><c>timeline.md</c>: the indicators and the whole timeline as a table;</item>
    /// <item><c>server/</c>: a copy of the server's working directory (<c>sb.json</c>, the SQLite database with request
    /// history and analytics, <c>logs/</c>, <c>server-output.log</c>), taken while the server still runs;</item>
    /// <item><c>pmset-log.txt</c> (macOS): the sleep and wake lines of <c>pmset -g log</c>.</item>
    /// </list>
    /// Not thread safe for two writes of the same level.
    /// </summary>
    public static class EvidenceWriter
    {
        #region Public-Methods

        /// <summary>
        /// The evidence folder of a level.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="runName">Report base name (<see cref="ReportWriter.BaseName"/>).</param>
        /// <param name="result">Level.</param>
        /// <returns>Absolute path. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static string FolderFor(BenchmarkContext context, string runName, LoadLevelResult result)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(runName);
            ArgumentNullException.ThrowIfNull(result);
            return Path.Combine(context.ResultsDirectory, runName, "failed-" + result.Arm + "-" + result.Mode + "-" + result.Level.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Write the evidence of a level.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="runName">Report base name.</param>
        /// <param name="result">Level (its summary and errors are written into <c>timeline.md</c>).</param>
        /// <param name="evidence">Built evidence.</param>
        /// <param name="server">Server whose working directory is copied, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The folder written. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument other than <paramref name="server"/> is null.</exception>
        public static async Task<string> WriteAsync(BenchmarkContext context, string runName, LoadLevelResult result, LevelEvidence evidence, ServerProcess? server,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(evidence);
            string dir = FolderFor(context, runName, result);
            Directory.CreateDirectory(dir);

            if (server != null && Directory.Exists(server.WorkingDirectory))
            {
                foreach (string problem in CopyTree(server.WorkingDirectory, Path.Combine(dir, "server")))
                    evidence.CollectionNotes.Add(problem);
            }

            if (OperatingSystem.IsMacOS())
            {
                string? pmset = await PmsetLogAsync(token).ConfigureAwait(false);
                if (pmset != null) await File.WriteAllTextAsync(Path.Combine(dir, "pmset-log.txt"), pmset, ReportWriter.Utf8, token).ConfigureAwait(false);
                else evidence.CollectionNotes.Add("pmset -g log could not be read.");
            }

            await File.WriteAllTextAsync(Path.Combine(dir, "timeline.json"), ReportWriter.ToJson(evidence), ReportWriter.Utf8, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(dir, "timeline.md"), RenderMarkdown(result, evidence), ReportWriter.Utf8, token).ConfigureAwait(false);
            return dir;
        }

        /// <summary>
        /// Render <c>timeline.md</c>.
        /// </summary>
        /// <param name="result">Level.</param>
        /// <param name="evidence">Built evidence.</param>
        /// <returns>Markdown. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static string RenderMarkdown(LoadLevelResult result, LevelEvidence evidence)
        {
            ArgumentNullException.ThrowIfNull(result);
            ArgumentNullException.ThrowIfNull(evidence);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Failed level " + evidence.Key);
            sb.AppendLine();
            sb.AppendLine("Monitored " + T(evidence.StartedUtc) + " to " + T(evidence.EndedUtc) + " UTC (measured from "
                + (evidence.MeasuredUtc.HasValue ? T(evidence.MeasuredUtc.Value) : "the start") + "). Errors: " + result.Summary.Failed + " ("
                + String.Join(", ", result.Errors.Select(kv => kv.Key + " " + kv.Value)) + "), first in the second at "
                + (evidence.FirstErrorUtc.HasValue ? T(evidence.FirstErrorUtc.Value) : "none") + ", last at "
                + (evidence.LastErrorUtc.HasValue ? T(evidence.LastErrorUtc.Value) : "none") + ".");
            sb.AppendLine();
            sb.AppendLine("## Indicators");
            sb.AppendLine();
            foreach (string indicator in evidence.Indicators) sb.AppendLine("- " + indicator);
            sb.AppendLine();
            sb.AppendLine("## Files");
            sb.AppendLine();
            sb.AppendLine("- `timeline.json`: this timeline, the health checks per origin per second (`Origins`), every health check arrival at the stubs (`HealthArrivals`), and every result the gateway recorded matched to its arrival (`GatewayChecks`).");
            sb.AppendLine("- `server/`: the server's working directory: `sb.json`, the SQLite database (request history, analytics, TCP sessions), `logs/`, and `server-output.log`.");
            if (OperatingSystem.IsMacOS()) sb.AppendLine("- `pmset-log.txt`: the machine's sleep and wake log.");
            sb.AppendLine();
            if (evidence.CollectionNotes.Count > 0)
            {
                sb.AppendLine("## Collection notes");
                sb.AppendLine();
                foreach (string note in evidence.CollectionNotes) sb.AppendLine("- " + note);
                sb.AppendLine();
            }
            sb.AppendLine("## Timeline");
            sb.AppendLine();
            TimelineRenderer.Render(sb, evidence.Seconds);
            return sb.ToString();
        }

        #endregion

        #region Private-Methods

        private static List<string> CopyTree(string source, string destination)
        {
            List<string> problems = new List<string>();
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(destination, Path.GetRelativePath(source, file));
                try
                {
                    string? parent = Path.GetDirectoryName(target);
                    if (parent != null) Directory.CreateDirectory(parent);
                    using (FileStream input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (FileStream output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                    }
                }
                catch (IOException e)
                {
                    problems.Add("Could not copy " + Path.GetFileName(file) + ": " + e.Message);
                }
                catch (UnauthorizedAccessException e)
                {
                    problems.Add("Could not copy " + Path.GetFileName(file) + ": " + e.Message);
                }
            }
            return problems;
        }

        private static async Task<string?> PmsetLogAsync(CancellationToken token)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo("pmset")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                info.ArgumentList.Add("-g");
                info.ArgumentList.Add("log");
                using (Process? process = Process.Start(info))
                {
                    if (process == null) return null;
                    using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(20));
                        Task<string> read = process.StandardOutput.ReadToEndAsync(cts.Token);
                        await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                        string all = await read.ConfigureAwait(false);
                        List<string> lines = all.Split('\n')
                            .Where(l => l.Contains("Sleep", StringComparison.Ordinal) || l.Contains("Wake", StringComparison.Ordinal) || l.Contains("Thermal", StringComparison.Ordinal))
                            .ToList();
                        return String.Join("\n", lines.Skip(Math.Max(0, lines.Count - 300))) + "\n";
                    }
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return null;
            }
        }

        private static string T(DateTime utc)
        {
            return utc.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
