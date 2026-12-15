#nullable enable

namespace Switchboard.Core.Settings
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What happens to a request when its script fails: it throws, runs past its time limit, returns something Switchboard
    /// cannot use, or its interpreter is not available. Added in 7.5.0.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ScriptFailureEnum>))]
    public enum ScriptFailureEnum
    {
        /// <summary>
        /// Answer the request with 500 (fail closed). The default, and the right choice for a script that decides who may
        /// do what.
        /// </summary>
        Reject,

        /// <summary>
        /// Go on as if the script had changed nothing (fail open).
        /// </summary>
        Continue
    }
}
