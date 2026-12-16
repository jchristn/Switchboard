#nullable enable

namespace Switchboard.Core.Settings
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// .NET and the NuGet packages for C# scripts (<c>Scripting.CSharp</c>). Added in 7.6.0.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public class CSharpScriptingSettings : ScriptLanguageSettings
    {
        #region Public-Members

        /// <summary>
        /// A project file (<c>.csproj</c>) whose packages are installed at startup, into a <c>packages</c> directory next to
        /// it, when they are not there yet. Installing needs the .NET SDK. Null (the default) for none.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ProjectFile
        {
            get => _ProjectFile;
            set => _ProjectFile = NormalizePath(value);
        }

        #endregion

        #region Private-Members

        private string? _ProjectFile = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults: <c>dotnet</c> from <c>PATH</c>, no packages.
        /// </summary>
        public CSharpScriptingSettings()
        {
        }

        #endregion
    }
}
