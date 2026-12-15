#nullable enable

namespace Switchboard.Scripting
{
    using System;
    using Switchboard.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Creates the runner of a language.
    /// </summary>
    internal static class ScriptRunnerFactory
    {
        #region Internal-Methods

        internal static IScriptRunner Create(ScriptLanguageEnum language, ScriptingSettings settings, LoggingModule? logging)
        {
            return language switch
            {
                ScriptLanguageEnum.Python => new PythonScriptRunner(settings.Python, logging),
                ScriptLanguageEnum.JavaScript => new JavaScriptScriptRunner(settings.JavaScript, logging),
                ScriptLanguageEnum.CSharp => new CSharpScriptRunner(settings.CSharp, logging),
                _ => throw new ArgumentOutOfRangeException(nameof(language))
            };
        }

        #endregion
    }
}
