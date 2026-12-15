#nullable enable

namespace Switchboard.Core.Scripting
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// State of a script. Added in 7.5.0.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ScriptStateEnum>))]
    public enum ScriptStateEnum
    {
        /// <summary>
        /// The script has not been loaded: the server has not started it yet, or runs no scripts.
        /// </summary>
        NotLoaded,

        /// <summary>
        /// The script loaded, and its last call did not fail.
        /// </summary>
        Ready,

        /// <summary>
        /// The script could not be loaded, or its last call failed.
        /// </summary>
        Failed
    }
}
