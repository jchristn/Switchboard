#nullable enable

namespace Switchboard.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Scripting;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Runs the scripts in <see cref="SwitchboardSettings.Scripting"/>. <see cref="AttachAsync"/> registers each script as a
    /// decision handler and response transform under its name, so an endpoint runs it by naming it in
    /// <c>Hooks.DecisionHandler</c>. Keep the host for as long as the daemon runs and dispose it after the daemon: that stops
    /// the interpreters. Thread safe.
    /// </summary>
    public sealed class ScriptHost : IScriptHost, IDisposable
    {
        #region Private-Members

        private const string _Header = "[Scripting] ";
        private const string _RequestStage = "request";
        private const string _ResponseStage = "response";
        private const string _Ok = "ok";
        private const string _Error = "error";
        private const string _Timeout = "timeout";
        private const string _Cancelled = "cancelled";
        private const int _MaxLoggedCharacters = 4096;
        private const int _MaxStatusCharacters = 256;

        private readonly LoggingModule? _Logging;
        private readonly Dictionary<ScriptLanguageEnum, IScriptRunner> _Runners = new Dictionary<ScriptLanguageEnum, IScriptRunner>();
        private readonly Dictionary<ScriptLanguageEnum, string> _RunnerErrors = new Dictionary<ScriptLanguageEnum, string>();
        private readonly Dictionary<ScriptLanguageEnum, int> _WorkerCounts = new Dictionary<ScriptLanguageEnum, int>();
        private readonly List<ScriptEntry> _Entries = new List<ScriptEntry>();
        private readonly List<ScriptStatus> _Invalid = new List<ScriptStatus>();
        private readonly object _Lock = new object();
        private readonly Dictionary<ScriptLanguageEnum, long> _FailedStarts = new Dictionary<ScriptLanguageEnum, long>();
        private readonly HashSet<ScriptLanguageEnum> _Starting = new HashSet<ScriptLanguageEnum>();
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private int _LongestTimeoutMs = 0;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Least time between two attempts to start an interpreter that could not be started, in milliseconds.
        /// </summary>
        internal int RestartIntervalMs { get; set; } = 10000;

        #endregion

        #region Constructors-and-Factories

        private ScriptHost(ScriptingSettings settings, LoggingModule? logging)
        {
            _Logging = logging;

            foreach (ScriptSettings script in settings.Scripts)
            {
                if (script == null) continue;

                List<ConfigurationIssue> errors = Check(script, settings);
                if (_Entries.Any(e => String.Equals(e.Settings.Name, script.Name, StringComparison.Ordinal)))
                    errors.Add(new ConfigurationIssue(ScriptingSettingsValidator.InvalidScriptCode, "Script '" + script.Name + "' is defined more than once.", false));

                if (errors.Count > 0)
                {
                    string message = String.Join(" ", errors.Select(e => e.Message));
                    _Logging?.Error(_Header + message + " It will not run.");
                    _Invalid.Add(new ScriptStatus(script) { State = ScriptStateEnum.Failed, LastError = Shorten(message, _MaxStatusCharacters), LastErrorUtc = DateTime.UtcNow });
                    continue;
                }

                if (!_Runners.TryGetValue(script.Language, out IScriptRunner? runner))
                {
                    ScriptLanguageSettings language = settings.ForLanguage(script.Language);
                    runner = ScriptRunnerFactory.Create(script.Language, settings, logging);
                    _Runners[script.Language] = runner;
                    _WorkerCounts[script.Language] = language.WorkerCount;
                    _LongestTimeoutMs = Math.Max(_LongestTimeoutMs, language.TimeoutMs);
                }

                _Entries.Add(new ScriptEntry(script, ScriptingSettingsValidator.ResolveScriptFile(script, settings.ForLanguage(script.Language))!, runner));
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the scripts in <paramref name="settings"/> for a daemon: register them with the daemon's current
        /// <see cref="SwitchboardDaemon.Callbacks"/>, start the interpreters, and load every script, so the first request
        /// does not wait and mistakes are logged now. Creating a virtual environment or installing packages can take minutes.
        /// To have scripts in place before the first request, construct the daemon with
        /// <see cref="SwitchboardHostOptions.AutoStart"/> false, call this method, then start the daemon.
        /// <para>
        /// A script or interpreter that does not work is logged and reported by <see cref="GetStatus"/>; it does not throw.
        /// The hook timeout (<see cref="SwitchboardCallbacks.HookTimeoutMs"/>) is raised when it is not longer than the
        /// scripts' own time limit, so that limit decides.
        /// </para>
        /// </summary>
        /// <param name="daemon">Daemon. Cannot be null.</param>
        /// <param name="settings">Settings the daemon was constructed with. Cannot be null.</param>
        /// <param name="token">Cancellation token. Cancelling stops the wait and the interpreters.</param>
        /// <returns>The running host, or null when no script is configured.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        /// <exception cref="InvalidOperationException">Thrown when the application already registered a handler under the name of a script.</exception>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="token"/> is cancelled.</exception>
        public static async Task<ScriptHost?> AttachAsync(SwitchboardDaemon daemon, SwitchboardSettings settings, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(daemon);
            ArgumentNullException.ThrowIfNull(settings);
            if (settings.Scripting.Scripts.Count == 0) return null;

            ScriptHost host = new ScriptHost(settings.Scripting, daemon.Logging);
            try
            {
                host.Register(daemon.Callbacks);
                daemon.ScriptHost = host;
                await host.StartAsync(token).ConfigureAwait(false);
                return host;
            }
            catch
            {
                if (ReferenceEquals(daemon.ScriptHost, host)) daemon.ScriptHost = null;
                host.Dispose();
                throw;
            }
        }

        /// <inheritdoc />
        public ScriptingStatus GetStatus()
        {
            ScriptingStatus status = new ScriptingStatus { Available = true };

            lock (_Lock)
            {
                foreach (KeyValuePair<ScriptLanguageEnum, IScriptRunner> runner in _Runners)
                {
                    string? version = runner.Value.InterpreterVersion;
                    status.Languages.Add(new ScriptLanguageStatus
                    {
                        Language = runner.Key,
                        Version = version,
                        WorkerCount = _WorkerCounts[runner.Key],
                        Error = _RunnerErrors.TryGetValue(runner.Key, out string? error) ? error : null
                    });
                }
            }

            status.Scripts.AddRange(_Entries.Select(e => e.GetStatus()));
            status.Scripts.AddRange(_Invalid);
            return status;
        }

        /// <summary>
        /// Stop the interpreters. Scripts that are running are stopped, and later calls fail.
        /// </summary>
        public void Dispose()
        {
            _Stop.Cancel();
            foreach (IScriptRunner runner in _Runners.Values) runner.Dispose();
        }

        #endregion

        #region Private-Methods

        private static List<ConfigurationIssue> Check(ScriptSettings script, ScriptingSettings settings)
        {
            // One script at a time, so a mistake in one does not stop the others.
            ScriptingSettings single = new ScriptingSettings { Python = settings.Python, JavaScript = settings.JavaScript, CSharp = settings.CSharp };
            single.Scripts.Add(script);
            return ScriptingSettingsValidator.Validate(single).Where(i => !i.IsWarning).ToList();
        }

        private void Register(SwitchboardCallbacks callbacks)
        {
            ScriptEntry? taken = _Entries.Find(e => callbacks.DecisionHandlers.ContainsKey(e.Settings.Name) || callbacks.ResponseTransforms.ContainsKey(e.Settings.Name));
            if (taken != null) throw new InvalidOperationException("The application already registered a handler named '" + taken.Settings.Name + "'; rename the script or the handler.");

            foreach (ScriptEntry entry in _Entries)
            {
                callbacks.DecisionHandlers[entry.Settings.Name] = (context, token) => DecideAsync(entry, context, token);
                callbacks.ResponseTransforms[entry.Settings.Name] = (context, token) => TransformAsync(entry, context, token);
            }

            if (callbacks.HookTimeoutMs <= _LongestTimeoutMs) callbacks.HookTimeoutMs = _LongestTimeoutMs + 1000;
        }

        private async Task StartAsync(CancellationToken token)
        {
            await Task.WhenAll(_Runners.Select(r => StartRunnerAsync(r.Key, r.Value, token))).ConfigureAwait(false);
        }

        private async Task StartRunnerAsync(ScriptLanguageEnum language, IScriptRunner runner, CancellationToken token)
        {
            List<ScriptEntry> entries = _Entries.Where(e => ReferenceEquals(e.Runner, runner)).ToList();

            try
            {
                await runner.StartAsync(token).ConfigureAwait(false);
                lock (_Lock) _RunnerErrors.Remove(language);
                _Logging?.Info(_Header + "started " + language + " " + runner.InterpreterVersion + " with " + _WorkerCounts[language] + " worker(s)");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                if (_Stop.IsCancellationRequested) return;
                _Logging?.Error(_Header + "unable to start " + language + ", its scripts will fail: " + Shorten(e.Message, _MaxLoggedCharacters));
                lock (_Lock)
                {
                    _RunnerErrors[language] = Shorten(e.Message, _MaxStatusCharacters);
                    _FailedStarts[language] = Stopwatch.GetTimestamp();
                }
                foreach (ScriptEntry entry in entries) entry.RecordLoad(language + " could not be started");
                return;
            }

            foreach (ScriptEntry entry in entries)
            {
                try
                {
                    ScriptRunResult result = await entry.Runner.LoadAsync(entry.File, token).ConfigureAwait(false);
                    LogOutput(entry, result);
                    if (!result.Success) throw Failure(result);
                    entry.RecordLoad(null);
                    _Logging?.Info(_Header + "loaded script '" + entry.Settings.Name + "' from " + entry.File);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _Logging?.Error(_Header + "unable to load script '" + entry.Settings.Name + "' from " + entry.File + ": " + Shorten(e.Message, _MaxLoggedCharacters));
                    entry.RecordLoad(Summary(entry, e));
                }
            }
        }

        // Starting an interpreter can install packages, so requests do not wait for it and do not each begin it: they fail, and
        // at most one attempt runs beside them.
        private void ThrowIfNotStarted(ScriptEntry entry)
        {
            ScriptLanguageEnum language = entry.Settings.Language;

            lock (_Lock)
            {
                if (!_RunnerErrors.ContainsKey(language)) return;

                if (Stopwatch.GetElapsedTime(_FailedStarts[language]).TotalMilliseconds >= RestartIntervalMs && _Starting.Add(language))
                    _ = Task.Run(() => RestartRunnerAsync(language, entry.Runner));
            }

            throw new ScriptException(_Error, language + " could not be started");
        }

        private async Task RestartRunnerAsync(ScriptLanguageEnum language, IScriptRunner runner)
        {
            try
            {
                await StartRunnerAsync(language, runner, _Stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                lock (_Lock) _Starting.Remove(language);
            }
        }

        private async Task<GatewayDecision> DecideAsync(ScriptEntry entry, GatewayDecisionContext context, CancellationToken token)
        {
            GatewayDecision decision = NewDecision(entry.Settings, null);
            if (!entry.Settings.OnRequest) return decision;

            bool succeeded = await CallAsync(entry, _RequestStage, context.RequestId, ScriptInput.ForRequest(entry.Settings.Name, context), data =>
            {
                string? state = ScriptOutput.ApplyToRequest(data, decision);
                decision.State = state;
                if (decision.ReplacementBody != null && context.BodyState != GatewayBodyStateEnum.Buffered)
                    throw new ScriptException("invalid_result", "'body' cannot be set, because the script was not given the body of this request; set Hooks.DecisionBodyLimitBytes on the endpoint");
                List<string> problems = decision.Validate(context.PreservePathDotSegments);
                if (problems.Count > 0) throw new ScriptException("invalid_result", String.Join(" ", problems));
            }, token).ConfigureAwait(false);

            // A result that failed half way may have left changes behind.
            return succeeded ? decision : NewDecision(entry.Settings, null);
        }

        private async Task TransformAsync(ScriptEntry entry, GatewayResponseContext context, CancellationToken token)
        {
            string input = ScriptInput.ForResponse(entry.Settings.Name, context, context.State as string);
            await CallAsync(entry, _ResponseStage, context.RequestId, input, data =>
            {
                // Applied to a copy first, so a result that fails half way changes nothing.
                GatewayResponseContext copy = new GatewayResponseContext
                {
                    Mode = context.Mode,
                    OriginStatusCode = context.OriginStatusCode,
                    StatusCode = context.StatusCode,
                    ContentType = context.ContentType,
                    Body = context.Body
                };
                copy.Headers.Add(context.Headers);

                ScriptOutput.ApplyToResponse(data, copy);
                List<string> problems = copy.Validate();
                if (problems.Count > 0) throw new ScriptException("invalid_result", String.Join(" ", problems));

                context.StatusCode = copy.StatusCode;
                context.ContentType = copy.ContentType;
                context.Body = copy.Body;
                context.Headers.Clear();
                context.Headers.Add(copy.Headers);
            }, token).ConfigureAwait(false);
        }

        private async Task<bool> CallAsync(ScriptEntry entry, string stage, string requestId, string input, Action<string?> apply, CancellationToken token)
        {
            long started = Stopwatch.GetTimestamp();
            string outcome = _Ok;
            string? error = null;

            try
            {
                ThrowIfNotStarted(entry);
                ScriptRunResult result = await entry.Runner.RunAsync(entry.File, input, token).ConfigureAwait(false);
                LogOutput(entry, result);
                if (!result.Success) throw Failure(result);
                apply(result.Data);
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // The client went away, or the endpoint's DecisionTimeoutMs passed: the gateway reports it, and it is not a
                // failure of the script.
                outcome = _Cancelled;
                throw;
            }
            catch (Exception e)
            {
                outcome = (e as ScriptException)?.Outcome ?? _Error;
                error = Summary(entry, e);
                bool proceed = entry.Settings.OnFailure == ScriptFailureEnum.Continue;
                _Logging?.Warn(_Header + "script '" + entry.Settings.Name + "' failed in the " + stage + " stage for request " + requestId
                    + (proceed ? ", going on without it" : "") + ": " + Shorten(e.Message, _MaxLoggedCharacters));
                if (proceed) return false;
                throw;
            }
            finally
            {
                if (outcome == _Cancelled) entry.RecordCancelled();
                else entry.RecordCall(error);
                ScriptTelemetry.Record(entry.Settings.Name, entry.Settings.Language.ToString(), stage, outcome, Stopwatch.GetElapsedTime(started).TotalSeconds);
            }
        }

        private static GatewayDecision NewDecision(ScriptSettings script, object? state)
        {
            GatewayDecision decision = GatewayDecision.Continue();
            decision.ResponseMode = script.OnResponse;
            decision.ResponseBufferLimitBytes = script.MaxResponseBodyBytes;
            decision.OnUnbufferableResponse = script.OnUnbufferableResponse;
            decision.BufferUnknownLength = script.OnResponse == GatewayResponseModeEnum.Buffered;
            decision.State = state;
            return decision;
        }

        private static ScriptException Failure(ScriptRunResult result)
        {
            if (result.Exception is TimeoutException) return new ScriptException(_Timeout, "the script did not finish in time", result.Exception);

            string details = !String.IsNullOrWhiteSpace(result.ErrorOutput) ? result.ErrorOutput.Trim() : result.Exception?.Message ?? "the script failed";
            return new ScriptException(_Error, details, result.Exception);
        }

        // One line for the status: Python names the error on the last line of its traceback, Node.js on the first line that
        // has one, and C# on the first line. The log has the whole text.
        private static string Summary(ScriptEntry entry, Exception e)
        {
            if (e is not ScriptException) return e.GetType().Name;

            string[] lines = e.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 0) return "the script failed";
            string line = entry.Settings.Language switch
            {
                ScriptLanguageEnum.Python => lines[lines.Length - 1],
                ScriptLanguageEnum.JavaScript => Array.Find(lines, l => l.Contains("Error", StringComparison.Ordinal)) ?? lines[0],
                _ => lines[0]
            };
            return Shorten(line, _MaxStatusCharacters);
        }

        private void LogOutput(ScriptEntry entry, ScriptRunResult result)
        {
            if (!String.IsNullOrWhiteSpace(result.ConsoleOutput))
                _Logging?.Info(_Header + "'" + entry.Settings.Name + "' printed: " + Shorten(result.ConsoleOutput.Trim(), _MaxLoggedCharacters));
            if (result.Success && !String.IsNullOrWhiteSpace(result.ErrorOutput))
                _Logging?.Warn(_Header + "'" + entry.Settings.Name + "' printed to standard error: " + Shorten(result.ErrorOutput.Trim(), _MaxLoggedCharacters));
        }

        private static string Shorten(string text, int length)
        {
            return text.Length <= length ? text : text.Substring(0, length) + "...";
        }

        #endregion
    }
}
