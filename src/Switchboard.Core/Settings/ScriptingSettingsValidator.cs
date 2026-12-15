#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;

    /// <summary>
    /// Checks <see cref="ScriptingSettings"/> without starting an interpreter. Used by <c>switchboard validate</c> and
    /// at startup, which logs the problems and leaves out the scripts that have one. Reads only whether files exist. Stateless and thread safe. Added in
    /// 7.5.0.
    /// </summary>
    public static class ScriptingSettingsValidator
    {
        #region Public-Members

        /// <summary>
        /// Error code for a script with an invalid or repeated name, an unknown language, a file outside of the script
        /// directory, or a response setting scripts do not support.
        /// </summary>
        public const string InvalidScriptCode = "InvalidScript";

        /// <summary>
        /// Error code for a script, interpreter, requirements, package, or project file that does not exist.
        /// </summary>
        public const string ScriptFileNotFoundCode = "ScriptFileNotFound";

        /// <summary>
        /// Warning code for a setting that has no effect, such as a script that runs neither for requests nor for
        /// responses.
        /// </summary>
        public const string ScriptSettingIgnoredCode = "ScriptSettingIgnored";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check the settings. Files are checked only for languages that a script uses.
        /// </summary>
        /// <param name="settings">Settings; null has no problems.</param>
        /// <returns>Errors and warnings. Never null.</returns>
        public static List<ConfigurationIssue> Validate(ScriptingSettings? settings)
        {
            List<ConfigurationIssue> issues = new List<ConfigurationIssue>();
            if (settings == null) return issues;

            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            HashSet<ScriptLanguageEnum> languages = new HashSet<ScriptLanguageEnum>();

            for (int i = 0; i < settings.Scripts.Count; i++)
            {
                ScriptSettings script = settings.Scripts[i];
                if (script == null)
                {
                    Error(issues, InvalidScriptCode, "Scripting.Scripts[" + i + "] is null.");
                    continue;
                }

                string label = script.Name.Length > 0 ? "Script '" + script.Name + "'" : "Scripting.Scripts[" + i + "]";
                if (!HookKeyRules.IsValid(script.Name)) Error(issues, InvalidScriptCode, label + " has an invalid Name: " + HookKeyRules.Description + ".");
                else if (!names.Add(script.Name)) Error(issues, InvalidScriptCode, label + " is defined more than once.");

                if (!Enum.IsDefined(script.Language))
                {
                    Error(issues, InvalidScriptCode, label + " has an unknown Language; use one of: " + String.Join(", ", Enum.GetNames<ScriptLanguageEnum>()) + ".");
                }
                else
                {
                    languages.Add(script.Language);
                    CheckScriptFile(issues, label, script, settings.ForLanguage(script.Language));
                }

                if (script.OnResponse != GatewayResponseModeEnum.None && script.OnResponse != GatewayResponseModeEnum.HeadersOnly && script.OnResponse != GatewayResponseModeEnum.Buffered)
                    Error(issues, InvalidScriptCode, label + " has an OnResponse that scripts do not support; use None, HeadersOnly, or Buffered.");
                if (script.OnUnbufferableResponse != UnbufferableResponseEnum.PassThrough && script.OnUnbufferableResponse != UnbufferableResponseEnum.Fail502)
                    Error(issues, InvalidScriptCode, label + " has an OnUnbufferableResponse that scripts do not support; use Fail502 or PassThrough.");
                if (!script.OnRequest && script.OnResponse == GatewayResponseModeEnum.None)
                    Warning(issues, label + " never runs: OnRequest is false and OnResponse is None.");
            }

            foreach (ScriptLanguageEnum language in languages) CheckLanguage(issues, language, settings.ForLanguage(language));
            return issues;
        }

        /// <summary>
        /// The full path of a script, or null when its <see cref="ScriptSettings.File"/> is empty, not a valid path, or
        /// outside of the script directory.
        /// </summary>
        /// <param name="script">Script. Cannot be null.</param>
        /// <param name="language">Settings of its language. Cannot be null.</param>
        /// <returns>Full path, or null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static string? ResolveScriptFile(ScriptSettings script, ScriptLanguageSettings language)
        {
            ArgumentNullException.ThrowIfNull(script);
            ArgumentNullException.ThrowIfNull(language);
            if (script.File.Length == 0 || script.File.Contains('\0')) return null;

            string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(language.ScriptDirectory)) + Path.DirectorySeparatorChar;
            string file = Path.GetFullPath(Path.Combine(directory, script.File));
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return file.StartsWith(directory, comparison) ? file : null;
        }

        #endregion

        #region Private-Methods

        private static void CheckScriptFile(List<ConfigurationIssue> issues, string label, ScriptSettings script, ScriptLanguageSettings language)
        {
            if (script.File.Length == 0)
            {
                Error(issues, InvalidScriptCode, label + " has no File.");
                return;
            }

            string? file = ResolveScriptFile(script, language);
            if (file == null) Error(issues, InvalidScriptCode, label + " has a File outside of the script directory '" + language.ScriptDirectory + "'.");
            else if (!File.Exists(file)) Error(issues, ScriptFileNotFoundCode, label + ": the file '" + file + "' does not exist.");
        }

        private static void CheckLanguage(List<ConfigurationIssue> issues, ScriptLanguageEnum language, ScriptLanguageSettings settings)
        {
            string section = "Scripting." + language + ".";
            CheckFile(issues, section + "Executable", settings.Executable);

            foreach (string name in settings.EnvironmentVariables.Keys)
                if (String.IsNullOrEmpty(name) || name.Contains('=') || name.Contains('\0'))
                    Error(issues, InvalidScriptCode, section + "EnvironmentVariables has an invalid name.");

            if (settings is PythonScriptingSettings python)
            {
                CheckFile(issues, section + nameof(python.RequirementsFile), python.RequirementsFile);
                if (python.RequirementsFile != null && python.VirtualEnvironmentPath == null)
                    Warning(issues, section + nameof(python.RequirementsFile) + " is not used without " + nameof(python.VirtualEnvironmentPath) + ".");
            }
            else if (settings is JavaScriptScriptingSettings javaScript)
            {
                CheckFile(issues, section + nameof(javaScript.PackageFile), javaScript.PackageFile);
                if (javaScript.NpmCommand != null && javaScript.PackageFile == null)
                    Warning(issues, section + nameof(javaScript.NpmCommand) + " is not used without " + nameof(javaScript.PackageFile) + ".");
            }
            else if (settings is CSharpScriptingSettings cSharp)
            {
                CheckFile(issues, section + nameof(cSharp.ProjectFile), cSharp.ProjectFile);
            }
        }

        private static void CheckFile(List<ConfigurationIssue> issues, string setting, string? path)
        {
            if (path != null && !File.Exists(path)) Error(issues, ScriptFileNotFoundCode, setting + ": the file '" + Path.GetFullPath(path) + "' does not exist.");
        }

        private static void Error(List<ConfigurationIssue> issues, string code, string message)
        {
            issues.Add(new ConfigurationIssue(code, message, false));
        }

        private static void Warning(List<ConfigurationIssue> issues, string message)
        {
            issues.Add(new ConfigurationIssue(ScriptSettingIgnoredCode, message, true));
        }

        #endregion
    }
}
