namespace Test.Benchmark.Sut
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Client.ServerSettings;

    /// <summary>
    /// Switchboard.Server (or, for a hook arm, Switchboard.BenchmarkHost) run as a child process from the working tree's build, in a fresh working directory under
    /// <c>benchmarks/.run/server</c> with a settings file the harness writes on every start (never reused). Output goes
    /// to <c>server-output.log</c> in that folder. Not thread safe.
    /// </summary>
    public sealed class ServerProcess : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The server's working directory. Never null.
        /// </summary>
        public string WorkingDirectory { get; }

        /// <summary>
        /// Path of the server assembly. Never null.
        /// </summary>
        public string Assembly { get; }

        /// <summary>
        /// Arguments passed after <c>--settings=</c>. Never null.
        /// </summary>
        public IReadOnlyList<string> ExtraArguments { get; }

        /// <summary>
        /// True while the process runs.
        /// </summary>
        public bool IsRunning
        {
            get { return _Process != null && !_Process.HasExited; }
        }

        #endregion

        #region Private-Members

        private Process? _Process = null;
        private StreamWriter? _Output = null;
        private readonly object _OutputLock = new object();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a server process definition. Nothing runs until <see cref="StartAsync"/>.
        /// </summary>
        /// <param name="assembly">Path of <c>Switchboard.Server.dll</c>.</param>
        /// <param name="workingDirectory">Working directory; deleted and recreated on start.</param>
        /// <param name="extraArguments">Arguments after <c>--settings=</c>, for example the benchmark host's
        /// <c>--hooks=</c>. Null is empty.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="assembly"/> or <paramref name="workingDirectory"/> is null.</exception>
        public ServerProcess(string assembly, string workingDirectory, IReadOnlyList<string>? extraArguments = null)
        {
            Assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
            WorkingDirectory = workingDirectory ?? throw new ArgumentNullException(nameof(workingDirectory));
            ExtraArguments = extraArguments ?? Array.Empty<string>();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write the settings and start the server.
        /// </summary>
        /// <param name="settings">Settings to write as <c>sb.json</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="FileNotFoundException">Thrown when the server assembly does not exist.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the process cannot be started.</exception>
        public async Task StartAsync(ServerSettingsDocument settings, CancellationToken token)
        {
            if (!File.Exists(Assembly))
                throw new FileNotFoundException(System.IO.Path.GetFileName(Assembly) + " not found at " + Assembly
                    + ". Build it first: dotnet build src/Switchboard.Server -c Release (and src/Test.BenchmarkHost for --hooks)", Assembly);

            if (Directory.Exists(WorkingDirectory)) Directory.Delete(WorkingDirectory, true);
            Directory.CreateDirectory(WorkingDirectory);

            string settingsPath = Path.Combine(WorkingDirectory, "sb.json");
            JsonSerializerOptions json = new JsonSerializerOptions { WriteIndented = true };
            await File.WriteAllTextAsync(settingsPath, JsonSerializer.Serialize(settings, json), token).ConfigureAwait(false);

            _Output = new StreamWriter(Path.Combine(WorkingDirectory, "server-output.log"));
            _Output.AutoFlush = true;

            ProcessStartInfo info = new ProcessStartInfo
            {
                FileName = DotnetHost(),
                WorkingDirectory = WorkingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true
            };
            info.ArgumentList.Add(Assembly);
            info.ArgumentList.Add("--settings=" + settingsPath);
            foreach (string argument in ExtraArguments) info.ArgumentList.Add(argument);

            Process process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.OutputDataReceived += OnOutput;
            process.ErrorDataReceived += OnOutput;
            if (!process.Start()) throw new InvalidOperationException("Could not start " + info.FileName + " " + Assembly + ".");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _Process = process;
        }

        /// <summary>
        /// The server's resident memory (working set) in bytes, or 0 when it is not running.
        /// </summary>
        /// <returns>Bytes.</returns>
        public long ResidentBytes()
        {
            Process? process = _Process;
            if (process == null) return 0;
            try
            {
                process.Refresh();
                return process.HasExited ? 0 : process.WorkingSet64;
            }
            catch (InvalidOperationException)
            {
                return 0;
            }
        }

        /// <summary>
        /// The server's total processor time so far, or null when it is not running.
        /// </summary>
        /// <returns>Processor time, or null.</returns>
        public TimeSpan? ProcessorTime()
        {
            Process? process = _Process;
            if (process == null) return null;
            try
            {
                process.Refresh();
                return process.HasExited ? null : process.TotalProcessorTime;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>
        /// The server's thread count, or null when it is not running.
        /// </summary>
        /// <returns>Threads, or null.</returns>
        public int? ThreadCount()
        {
            Process? process = _Process;
            if (process == null) return null;
            try
            {
                return process.HasExited ? null : process.Threads.Count;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>
        /// The last lines of the server's output, for error messages.
        /// </summary>
        /// <param name="lines">Lines to return.</param>
        /// <returns>Text. Never null.</returns>
        public string Tail(int lines)
        {
            string path = Path.Combine(WorkingDirectory, "server-output.log");
            try
            {
                string[] all;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader reader = new StreamReader(fs))
                {
                    all = reader.ReadToEnd().Split('\n');
                }
                int start = Math.Max(0, all.Length - lines);
                return String.Join("\n", all, start, all.Length - start);
            }
            catch (IOException)
            {
                return "";
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            Process? process = _Process;
            _Process = null;
            if (process != null)
            {
                try
                {
                    if (!process.HasExited) process.Kill(true);
                    using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    {
                        await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                    }
                }
                catch (InvalidOperationException)
                {
                }
                catch (OperationCanceledException)
                {
                }
                process.Dispose();
            }

            lock (_OutputLock)
            {
                _Output?.Dispose();
                _Output = null;
            }
        }

        #endregion

        #region Private-Methods

        private void OnOutput(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            lock (_OutputLock)
            {
                _Output?.WriteLine(e.Data);
            }
        }

        private static string DotnetHost()
        {
            string? host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
            if (!String.IsNullOrEmpty(host) && File.Exists(host)) return host;
            return "dotnet";
        }

        #endregion
    }
}
