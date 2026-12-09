namespace Test.Benchmark.Reporting
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography;
    using System.Text;
    using Test.Benchmark.Sut;

    /// <summary>
    /// Captures provenance: git state (dirty includes untracked files), build hashes, machine, and options.
    /// </summary>
    public static class ProvenanceCollector
    {
        #region Public-Methods

        /// <summary>
        /// Capture provenance at the start of a run.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="stack">Stack options, or null for commands that start no stack.</param>
        /// <param name="sutUrl">SUT URL. Never null.</param>
        /// <param name="dataset">Dataset name.</param>
        /// <param name="datasetSha256">Dataset hash.</param>
        /// <param name="httpClient">HTTP client description.</param>
        /// <returns>Provenance. Never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
        public static Provenance Capture(BenchmarkContext context, StackOptions? stack, string sutUrl, string dataset, string datasetSha256, string httpClient)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            Provenance p = new Provenance();
            p.StartedUtc = DateTime.UtcNow;
            p.SutUrl = sutUrl;
            p.HarnessVersion = BenchmarkContext.HarnessVersion;

            string commit = Git(context.RepoRoot, "rev-parse HEAD").Trim();
            string status = Git(context.RepoRoot, "status --porcelain --untracked-files=all");
            List<string> dirty = status.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();
            if (String.IsNullOrEmpty(commit)) commit = "unknown";
            p.ProductCommit = commit + (dirty.Count > 0 ? "-dirty" : "");
            p.HarnessCommit = p.ProductCommit;
            p.DirtyPaths = dirty.Take(20).ToList();

            if (stack != null)
            {
                p.ServerAssembly = context.Relative(stack.ServerAssembly);
                p.Hooks = stack.Hooks;
                p.ServerAssemblySha256 = FileSha256(stack.ServerAssembly);
                string? dir = Path.GetDirectoryName(stack.ServerAssembly);
                if (dir != null) p.CoreAssemblySha256 = FileSha256(Path.Combine(dir, "Switchboard.Core.dll"));
            }

            p.MachineName = Environment.MachineName;
            p.OperatingSystem = RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")";
            p.Cpu = CpuModel();
            p.CoreCount = Environment.ProcessorCount;
            p.MemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            p.Runtime = RuntimeInformation.FrameworkDescription;
            p.MachineId = Sha256Hex(p.MachineName + "|" + p.Cpu + "|" + p.CoreCount).Substring(0, 16);
            p.Dataset = dataset;
            p.DatasetSha256 = datasetSha256;
            p.HttpClient = httpClient;
            p.EnvironmentNote = context.Arguments.GetString("environment-note", "") ?? "";
            p.CommandLine = context.Arguments.CommandLine;
            return p;
        }

        /// <summary>
        /// Remove the machine name from a report meant to be committed. The machine fingerprint stays.
        /// </summary>
        /// <param name="p">Provenance.</param>
        public static void Scrub(Provenance p)
        {
            if (p == null) return;
            p.MachineName = "(scrubbed)";
            p.CommandLine = p.CommandLine.Replace(Environment.UserName, "(user)");
        }

        /// <summary>
        /// Lower-case hex SHA-256 of a string.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>Hex. Never null.</returns>
        public static string Sha256Hex(string text)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        #endregion

        #region Private-Methods

        private static string FileSha256(string path)
        {
            if (!File.Exists(path)) return "(missing)";
            using (FileStream fs = File.OpenRead(path))
            {
                return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            }
        }

        private static string CpuModel()
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                {
                    string brand = Run("sysctl", "-n machdep.cpu.brand_string", null).Trim();
                    if (brand.Length > 0) return brand;
                }
                else if (OperatingSystem.IsLinux() && File.Exists("/proc/cpuinfo"))
                {
                    string? line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
                    if (line != null && line.Contains(':')) return line.Substring(line.IndexOf(':') + 1).Trim();
                }
                else if (OperatingSystem.IsWindows())
                {
                    string? id = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER");
                    if (!String.IsNullOrEmpty(id)) return id;
                }
            }
            catch (Exception e) when (e is IOException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
            {
            }
            return RuntimeInformation.ProcessArchitecture.ToString();
        }

        private static string Git(string repoRoot, string arguments)
        {
            try
            {
                return Run("git", arguments, repoRoot);
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
            {
                return "";
            }
        }

        private static string Run(string file, string arguments, string? workingDirectory)
        {
            ProcessStartInfo info = new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            if (workingDirectory != null) info.WorkingDirectory = workingDirectory;
            using (Process? process = Process.Start(info))
            {
                if (process == null) return "";
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit(10000);
                return process.ExitCode == 0 ? output : "";
            }
        }

        #endregion
    }
}
