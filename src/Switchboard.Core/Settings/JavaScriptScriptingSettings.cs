#nullable enable

namespace Switchboard.Core.Settings
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Node.js and its packages (<c>Scripting.JavaScript</c>). Added in 7.5.0.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public class JavaScriptScriptingSettings : ScriptLanguageSettings
    {
        #region Public-Members

        /// <summary>
        /// A <c>package.json</c> whose packages are installed at startup when there is no <c>node_modules</c> directory next
        /// to it, or null (the default) for none. Node.js looks for packages in the script directory and the directories
        /// above it, so the file belongs in one of them.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? PackageFile
        {
            get => _PackageFile;
            set => _PackageFile = NormalizePath(value);
        }

        /// <summary>
        /// Command that installs the packages, as a full path and filename or a name to find in <c>PATH</c>. Null (the
        /// default) uses the npm next to Node.js, or else the one in <c>PATH</c>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? NpmCommand
        {
            get => _NpmCommand;
            set => _NpmCommand = NormalizePath(value);
        }

        #endregion

        #region Private-Members

        private string? _PackageFile = null;
        private string? _NpmCommand = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults: Node.js from <c>PATH</c>, no packages.
        /// </summary>
        public JavaScriptScriptingSettings()
        {
        }

        #endregion
    }
}
