#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What every script language has in common: where the interpreter and the scripts are, how many scripts run at once,
    /// and for how long. Relative paths are relative to the working directory of the process, where <c>sb.json</c> is. Added
    /// in 7.5.0.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public abstract class ScriptLanguageSettings
    {
        #region Public-Members

        /// <summary>
        /// Default <see cref="ScriptDirectory"/>.
        /// </summary>
        public const string DefaultScriptDirectory = "./scripts/";

        /// <summary>
        /// Smallest <see cref="TimeoutMs"/>, in milliseconds.
        /// </summary>
        public const int MinTimeoutMs = 10;

        /// <summary>
        /// Largest <see cref="TimeoutMs"/>, in milliseconds.
        /// </summary>
        public const int MaxTimeoutMs = 50000;

        /// <summary>
        /// Full path and filename of the interpreter. Null (the default) uses the first one found in the <c>PATH</c>
        /// environment variable: <c>python3</c> or <c>python</c>, <c>node</c>, and <c>dotnet</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Executable
        {
            get => _Executable;
            set => _Executable = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Directory that holds the scripts, and the working directory they run in. Default is <c>./scripts/</c>. Null and
        /// empty set the default.
        /// </summary>
        public string ScriptDirectory
        {
            get => _ScriptDirectory;
            set => _ScriptDirectory = String.IsNullOrWhiteSpace(value) ? DefaultScriptDirectory : value.Trim();
        }

        /// <summary>
        /// Interpreter processes to keep running, which is also how many scripts of this language run at the same time.
        /// Further requests wait for a free one. Default is 4. Minimum is 1. Maximum is 256. Values are clamped.
        /// </summary>
        public int WorkerCount
        {
            get => _WorkerCount;
            set => _WorkerCount = Math.Clamp(value, 1, 256);
        }

        /// <summary>
        /// Most time one call of a script may take, in milliseconds, including the wait for a free worker. A script that is
        /// still running is stopped, and its process replaced. Default is 3,000. Minimum is 10. Maximum is 50,000. Values
        /// are clamped.
        /// </summary>
        public int TimeoutMs
        {
            get => _TimeoutMs;
            set => _TimeoutMs = Math.Clamp(value, MinTimeoutMs, MaxTimeoutMs);
        }

        /// <summary>
        /// True (the default) to load a script again when its file changes, without a restart. Modules it uses are not
        /// checked, except files a C# script names with <c>#load</c> or <c>#r</c>.
        /// </summary>
        public bool ReloadOnChange { get; set; } = true;

        /// <summary>
        /// Environment variables for the interpreter, in addition to those Switchboard runs with. A null value removes a
        /// variable. The management API shows the names and masks the values. Never null.
        /// </summary>
        public Dictionary<string, string?> EnvironmentVariables
        {
            get => _EnvironmentVariables;
            set => _EnvironmentVariables = value ?? new Dictionary<string, string?>();
        }

        #endregion

        #region Private-Members

        private string? _Executable = null;
        private string _ScriptDirectory = DefaultScriptDirectory;
        private int _WorkerCount = 4;
        private int _TimeoutMs = 3000;
        private Dictionary<string, string?> _EnvironmentVariables = new Dictionary<string, string?>();

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Trim a path, and make an empty one null.
        /// </summary>
        /// <param name="value">Path; may be null.</param>
        /// <returns>Path, or null.</returns>
        protected static string? NormalizePath(string? value)
        {
            return String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        #endregion
    }
}
