#nullable enable

namespace Switchboard.Scripting
{
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PythonSharp;
    using Switchboard.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Runs Python scripts with PythonSharp.
    /// </summary>
    internal sealed class PythonScriptRunner : IScriptRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string? InterpreterVersion => _Runner.InterpreterVersion;

        #endregion

        #region Private-Members

        private readonly PythonRunner _Runner;
        private volatile bool _Starting = false;

        #endregion

        #region Constructors-and-Factories

        internal PythonScriptRunner(PythonScriptingSettings settings, LoggingModule? logging)
        {
            PythonEnvironment environment = new PythonEnvironment();
            environment.ExecutionMode = ExecutionModeEnum.Worker;
            environment.ScriptPath = Path.GetFullPath(settings.ScriptDirectory);
            environment.WorkerCount = settings.WorkerCount;
            environment.TimeoutMs = settings.TimeoutMs;
            environment.ReloadOnChange = settings.ReloadOnChange;
            if (settings.Executable != null) environment.PythonExecutable = settings.Executable;
            if (settings.VirtualEnvironmentPath != null) environment.VirtualEnvironmentPath = settings.VirtualEnvironmentPath;
            if (settings.RequirementsFile != null) environment.RequirementsFile = settings.RequirementsFile;

            foreach (KeyValuePair<string, string?> variable in settings.EnvironmentVariables)
                environment.EnvironmentVariables[variable.Key] = variable.Value!;

            _Runner = new PythonRunner(environment);
            _Runner.Logging.LogHeader = "[Python]";
            _Runner.Logging.ConsoleLogging = false;
            // What scripts print is logged by the script host with the name of the script.
            _Runner.Logging.LogConsoleOutput = false;
            _Runner.Logging.LogErrorOutput = false;
            if (logging != null)
            {
                _Runner.Logging.Logger = (severity, message) =>
                {
                    // Packages that could not be installed. The script host reports the failures of a script itself.
                    if (_Starting && severity >= PythonSharp.Severity.Warn) logging.Warn(message);
                    else logging.Debug(message);
                };
            }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task StartAsync(CancellationToken token)
        {
            _Starting = true;
            _Runner.Logging.LogErrorOutput = true;
            try
            {
                await _Runner.StartAsync(token).ConfigureAwait(false);
            }
            finally
            {
                _Runner.Logging.LogErrorOutput = false;
                _Starting = false;
            }
        }

        /// <inheritdoc />
        public async Task<ScriptRunResult> LoadAsync(string file, CancellationToken token)
        {
            return Convert(await _Runner.LoadScriptAsync(file, token).ConfigureAwait(false));
        }

        /// <inheritdoc />
        public async Task<ScriptRunResult> RunAsync(string file, string input, CancellationToken token)
        {
            return Convert(await _Runner.RunScriptAsync(file, input, token: token).ConfigureAwait(false));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Runner.Dispose();
        }

        #endregion

        #region Private-Methods

        private static ScriptRunResult Convert(PythonResult result)
        {
            return new ScriptRunResult
            {
                Success = result.Success,
                Data = result.Data,
                ConsoleOutput = result.ConsoleOutput,
                ErrorOutput = result.ErrorOutput,
                Exception = result.Exception
            };
        }

        #endregion
    }
}
