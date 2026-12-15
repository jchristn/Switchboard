#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Scripts that inspect and change requests and responses, and the interpreters that run them (<c>Scripting</c> in
    /// <c>sb.json</c>). The standalone server runs them; an application that embeds Switchboard adds the
    /// <c>Switchboard.Scripting</c> package. Read at start, so a change needs a restart. The management API shows these
    /// settings but cannot change them, because scripts run with the permissions of the server. Added in 7.5.0.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public class ScriptingSettings
    {
        #region Public-Members

        /// <summary>
        /// The Python interpreter. Started only when a script uses it. Never null.
        /// </summary>
        public PythonScriptingSettings Python
        {
            get => _Python;
            set => _Python = value ?? new PythonScriptingSettings();
        }

        /// <summary>
        /// Node.js. Started only when a script uses it. Never null.
        /// </summary>
        public JavaScriptScriptingSettings JavaScript
        {
            get => _JavaScript;
            set => _JavaScript = value ?? new JavaScriptScriptingSettings();
        }

        /// <summary>
        /// .NET for C# scripts. Started only when a script uses it. Never null. Added in 7.6.0.
        /// </summary>
        public CSharpScriptingSettings CSharp
        {
            get => _CSharp;
            set => _CSharp = value ?? new CSharpScriptingSettings();
        }

        /// <summary>
        /// The scripts endpoints can name in <c>Hooks.DecisionHandler</c>. Empty by default. Never null.
        /// </summary>
        public List<ScriptSettings> Scripts
        {
            get => _Scripts;
            set => _Scripts = value ?? new List<ScriptSettings>();
        }

        #endregion

        #region Private-Members

        private PythonScriptingSettings _Python = new PythonScriptingSettings();
        private JavaScriptScriptingSettings _JavaScript = new JavaScriptScriptingSettings();
        private CSharpScriptingSettings _CSharp = new CSharpScriptingSettings();
        private List<ScriptSettings> _Scripts = new List<ScriptSettings>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate without scripts.
        /// </summary>
        public ScriptingSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The settings of one language.
        /// </summary>
        /// <param name="language">Language.</param>
        /// <returns>Settings. Never null.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown for a value that is not a language.</exception>
        public ScriptLanguageSettings ForLanguage(ScriptLanguageEnum language)
        {
            return language switch
            {
                ScriptLanguageEnum.Python => _Python,
                ScriptLanguageEnum.JavaScript => _JavaScript,
                ScriptLanguageEnum.CSharp => _CSharp,
                _ => throw new ArgumentOutOfRangeException(nameof(language))
            };
        }

        #endregion
    }
}
