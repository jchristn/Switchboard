#nullable enable

namespace Switchboard.Core.Settings
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// Language of a script (<see cref="ScriptSettings.Language"/>), which is also the interpreter that runs it. Added in
    /// 7.5.0.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ScriptLanguageEnum>))]
    public enum ScriptLanguageEnum
    {
        /// <summary>
        /// Python 3, run by the interpreter in <see cref="ScriptingSettings.Python"/>.
        /// </summary>
        Python,

        /// <summary>
        /// JavaScript, run by Node.js as set in <see cref="ScriptingSettings.JavaScript"/>.
        /// </summary>
        JavaScript,

        /// <summary>
        /// C#, compiled by Switchboard and run by .NET as set in <see cref="ScriptingSettings.CSharp"/>. Added in 7.6.0.
        /// </summary>
        CSharp
    }
}
