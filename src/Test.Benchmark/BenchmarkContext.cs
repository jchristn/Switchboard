namespace Test.Benchmark
{
    using System;
    using System.IO;
    using System.Threading;
    using Test.Benchmark.Sut;

    /// <summary>
    /// Shared state for one harness invocation: the parsed arguments, the repository paths, and the cancellation token
    /// raised by Ctrl+C. Paths always resolve from the repository root (the first folder, walking up from the executable
    /// and then from the working directory, that contains both <c>.git</c> and <c>benchmarks</c>), never from the
    /// working directory. Immutable after construction; safe to share across threads.
    /// </summary>
    public class BenchmarkContext
    {
        #region Public-Members

        /// <summary>
        /// Harness version, recorded in every report separately from the product commit.
        /// </summary>
        public const string HarnessVersion = "1.0.0";

        /// <summary>
        /// Parsed arguments. Never null.
        /// </summary>
        public BenchmarkArguments Arguments { get; }

        /// <summary>
        /// Repository root. Never null.
        /// </summary>
        public string RepoRoot { get; }

        /// <summary>
        /// The <c>benchmarks</c> folder. Never null.
        /// </summary>
        public string BenchmarksDirectory
        {
            get { return Path.Combine(RepoRoot, "benchmarks"); }
        }

        /// <summary>
        /// Where reports are written (<c>benchmarks/results</c>, git-ignored). Never null.
        /// </summary>
        public string ResultsDirectory
        {
            get { return Path.Combine(BenchmarksDirectory, "results"); }
        }

        /// <summary>
        /// Scratch folder for the server's working directory and logs (<c>benchmarks/.run</c>, git-ignored). Never null.
        /// </summary>
        public string RunDirectory
        {
            get { return Path.Combine(BenchmarksDirectory, ".run"); }
        }

        /// <summary>
        /// Committed baselines the CI gate compares against (<c>benchmarks/baselines</c>). Never null.
        /// </summary>
        public string BaselinesDirectory
        {
            get { return Path.Combine(BenchmarksDirectory, "baselines"); }
        }

        /// <summary>
        /// Cancelled when the user presses Ctrl+C.
        /// </summary>
        public CancellationToken Token { get; }

        /// <summary>
        /// Watches for system sleep and process freezes during the run (and keeps the machine awake). Never null.
        /// </summary>
        public HostSuspendMonitor Host { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a context.
        /// </summary>
        /// <param name="arguments">Parsed arguments.</param>
        /// <param name="token">Cancellation token raised by Ctrl+C.</param>
        /// <param name="host">Host suspend monitor, already started; null for one that is never started (records nothing).</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="arguments"/> is null.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown when no repository root can be found.</exception>
        public BenchmarkContext(BenchmarkArguments arguments, CancellationToken token, HostSuspendMonitor? host = null)
        {
            Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
            Token = token;
            Host = host ?? new HostSuspendMonitor();

            string? explicitRoot = arguments.GetString("repo-root", null);
            RepoRoot = !String.IsNullOrEmpty(explicitRoot)
                ? Path.GetFullPath(explicitRoot)
                : (FindRepoRoot(AppContext.BaseDirectory) ?? FindRepoRoot(Environment.CurrentDirectory)
                    ?? throw new DirectoryNotFoundException("Could not find the repository root (a folder containing .git and benchmarks) above "
                        + AppContext.BaseDirectory + " or " + Environment.CurrentDirectory + ". Pass --repo-root."));
            arguments.Record("repo-root", String.IsNullOrEmpty(explicitRoot) ? "(found)" : "(given)");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A path relative to the repository root, with forward slashes, for reports. Paths outside the root are returned
        /// as the file name only, so committed reports never carry a user's home folder.
        /// </summary>
        /// <param name="path">Absolute path.</param>
        /// <returns>The relative path. Never null.</returns>
        public string Relative(string path)
        {
            string full = Path.GetFullPath(path);
            string relative = Path.GetRelativePath(RepoRoot, full);
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative)) return Path.GetFileName(full);
            return relative.Replace('\\', '/');
        }

        #endregion

        #region Private-Methods

        private static string? FindRepoRoot(string start)
        {
            DirectoryInfo? dir = new DirectoryInfo(start);
            while (dir != null)
            {
                string git = Path.Combine(dir.FullName, ".git");
                bool hasGit = Directory.Exists(git) || File.Exists(git);
                if (hasGit && Directory.Exists(Path.Combine(dir.FullName, "benchmarks"))) return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }

        #endregion
    }
}
