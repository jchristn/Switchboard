#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// One script, by name. An endpoint runs it by naming it in <c>Hooks.DecisionHandler</c>; several endpoints can name the
    /// same script. Added in 7.5.0.
    /// </summary>
    /// <remarks>Not thread safe for writes; treat as read-only once the daemon starts.</remarks>
    public class ScriptSettings
    {
        #region Public-Members

        /// <summary>
        /// Name endpoints use to refer to the script: 1 to 64 letters, digits, <c>_</c>, <c>-</c>, <c>.</c>, and <c>:</c>,
        /// unique among the scripts, upper and lower case differ. Never null.
        /// </summary>
        public string Name
        {
            get => _Name;
            set => _Name = value?.Trim() ?? "";
        }

        /// <summary>
        /// Language of the script. Default is <see cref="ScriptLanguageEnum.Python"/>.
        /// </summary>
        public ScriptLanguageEnum Language { get; set; } = ScriptLanguageEnum.Python;

        /// <summary>
        /// Script file, relative to the language's <see cref="ScriptLanguageSettings.ScriptDirectory"/>. It must be inside
        /// of that directory. Never null.
        /// </summary>
        public string File
        {
            get => _File;
            set => _File = value?.Trim() ?? "";
        }

        /// <summary>
        /// True (the default) to run the script for each request before it is sent to an origin.
        /// </summary>
        public bool OnRequest { get; set; } = true;

        /// <summary>
        /// What the script sees of each response from an origin. <see cref="GatewayResponseModeEnum.None"/> (the default)
        /// does not run it for responses, <see cref="GatewayResponseModeEnum.HeadersOnly"/> runs it with the status and
        /// headers, and <see cref="GatewayResponseModeEnum.Buffered"/> also with the body. Other values are not valid for
        /// scripts. A response that goes through a script is not cached.
        /// </summary>
        public GatewayResponseModeEnum OnResponse { get; set; } = GatewayResponseModeEnum.None;

        /// <summary>
        /// Largest response body handed to the script with <see cref="GatewayResponseModeEnum.Buffered"/>, in bytes. Default
        /// is 1 MiB. Minimum is 1 KiB. Maximum is 256 MiB. Values are clamped.
        /// </summary>
        public long MaxResponseBodyBytes
        {
            get => _MaxResponseBodyBytes;
            set => _MaxResponseBodyBytes = Math.Clamp(value, 1024, GatewayDecision.MaxResponseBufferLimitBytes);
        }

        /// <summary>
        /// What happens when a response body cannot be handed to a script that asks for it: it is larger than
        /// <see cref="MaxResponseBodyBytes"/>, a server-sent event stream, or compressed in a way Switchboard cannot decode.
        /// <see cref="UnbufferableResponseEnum.Fail502"/> (the default) answers 502, so a script that removes data from
        /// responses cannot be bypassed; <see cref="UnbufferableResponseEnum.PassThrough"/> runs the script without the body
        /// and relays the body unchanged. <see cref="UnbufferableResponseEnum.Stream"/> is not valid for scripts.
        /// </summary>
        public UnbufferableResponseEnum OnUnbufferableResponse { get; set; } = UnbufferableResponseEnum.Fail502;

        /// <summary>
        /// What happens to the request when the script fails. Default is <see cref="ScriptFailureEnum.Reject"/>.
        /// </summary>
        public ScriptFailureEnum OnFailure { get; set; } = ScriptFailureEnum.Reject;

        #endregion

        #region Private-Members

        private string _Name = "";
        private string _File = "";
        private long _MaxResponseBodyBytes = GatewayDecision.DefaultResponseBufferLimitBytes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a Python script without a name or file.
        /// </summary>
        public ScriptSettings()
        {
        }

        #endregion
    }
}
