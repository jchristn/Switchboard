namespace Test.Benchmark.Reporting
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Writes and reads reports: a JSON file for machines and a Markdown file for people, with the same base name
    /// <c>{yyyyMMdd-HHmmss UTC}-{kind}-{dataset}[-{label}]</c>, UTF-8 without a BOM.
    /// </summary>
    public static class ReportWriter
    {
        #region Private-Members

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { WriteIndented = true };
        private static readonly UTF8Encoding _Utf8 = new UTF8Encoding(false);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write a report into the results folder. The effective options are copied into the provenance first.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="report">Report.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Path of the JSON file. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static async Task<string> WriteAsync(BenchmarkContext context, BenchReport report, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (report == null) throw new ArgumentNullException(nameof(report));
            Directory.CreateDirectory(context.ResultsDirectory);

            string basePath = Path.Combine(context.ResultsDirectory, BaseName(report));
            await WriteToAsync(context, report, basePath, token).ConfigureAwait(false);
            return basePath + ".json";
        }

        /// <summary>
        /// The base name of a report's files (no folder, no extension): <c>{yyyyMMdd-HHmmss UTC}-{kind}-{dataset}[-{label}]</c>.
        /// Evidence of failed load levels goes into a folder of this name.
        /// </summary>
        /// <param name="report">Report.</param>
        /// <returns>Name. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="report"/> is null.</exception>
        public static string BaseName(BenchReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            return report.Provenance.StartedUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + report.Kind + "-" + report.Dataset
                + (String.IsNullOrEmpty(report.Label) ? "" : "-" + report.Label);
        }

        /// <summary>
        /// Write a report to an explicit base path (no extension), for baselines.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="report">Report.</param>
        /// <param name="basePath">Path without extension.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task WriteToAsync(BenchmarkContext context, BenchReport report, string basePath, CancellationToken token)
        {
            report.Provenance.Options = context.Arguments.EffectiveOptions;
            string? dir = Path.GetDirectoryName(basePath);
            if (dir != null) Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(basePath + ".json", JsonSerializer.Serialize(report, _Json), _Utf8, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(basePath + ".md", MarkdownRenderer.Render(report), _Utf8, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a JSON report.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Report. Never null.</returns>
        /// <exception cref="InvalidDataException">Thrown when the file is not a report.</exception>
        public static async Task<BenchReport> ReadAsync(string path, CancellationToken token)
        {
            string json = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
            BenchReport? report = JsonSerializer.Deserialize<BenchReport>(json, _Json);
            if (report == null || String.IsNullOrEmpty(report.Kind)) throw new InvalidDataException(path + " is not a benchmark report.");
            return report;
        }

        /// <summary>
        /// Serialize any object as indented JSON.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>JSON. Never null.</returns>
        public static string ToJson(object value)
        {
            return JsonSerializer.Serialize(value, value.GetType(), _Json);
        }

        /// <summary>
        /// UTF-8 without a BOM.
        /// </summary>
        public static Encoding Utf8
        {
            get { return _Utf8; }
        }

        #endregion
    }
}
