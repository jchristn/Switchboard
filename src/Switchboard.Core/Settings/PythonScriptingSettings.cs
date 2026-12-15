#nullable enable

namespace Switchboard.Core.Settings
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// The Python interpreter and its virtual environment (<c>Scripting.Python</c>). Added in 7.5.0.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public class PythonScriptingSettings : ScriptLanguageSettings
    {
        #region Public-Members

        /// <summary>
        /// Directory of the virtual environment to run scripts in, or null (the default) for none. It is created at startup
        /// when it does not exist.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? VirtualEnvironmentPath
        {
            get => _VirtualEnvironmentPath;
            set => _VirtualEnvironmentPath = NormalizePath(value);
        }

        /// <summary>
        /// A <c>requirements.txt</c> to install when the virtual environment is created, or null (the default) for none.
        /// Needs <see cref="VirtualEnvironmentPath"/>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? RequirementsFile
        {
            get => _RequirementsFile;
            set => _RequirementsFile = NormalizePath(value);
        }

        #endregion

        #region Private-Members

        private string? _VirtualEnvironmentPath = null;
        private string? _RequirementsFile = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults: Python from <c>PATH</c>, no virtual environment.
        /// </summary>
        public PythonScriptingSettings()
        {
        }

        #endregion
    }
}
