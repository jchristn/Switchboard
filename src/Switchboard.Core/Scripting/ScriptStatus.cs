#nullable enable

namespace Switchboard.Core.Scripting
{
    using System;
    using Switchboard.Core.Settings;

    /// <summary>
    /// State of one script on this instance. Added in 7.5.0.
    /// </summary>
    public class ScriptStatus
    {
        #region Public-Members

        /// <summary>
        /// Name endpoints use in <c>Hooks.DecisionHandler</c>.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Language.
        /// </summary>
        public ScriptLanguageEnum Language { get; set; } = ScriptLanguageEnum.Python;

        /// <summary>
        /// Script file, as configured.
        /// </summary>
        public string File { get; set; } = "";

        /// <summary>
        /// True when the script runs for requests.
        /// </summary>
        public bool OnRequest { get; set; } = true;

        /// <summary>
        /// What the script sees of responses.
        /// </summary>
        public GatewayResponseModeEnum OnResponse { get; set; } = GatewayResponseModeEnum.None;

        /// <summary>
        /// What happens to a request when the script fails.
        /// </summary>
        public ScriptFailureEnum OnFailure { get; set; } = ScriptFailureEnum.Reject;

        /// <summary>
        /// State.
        /// </summary>
        public ScriptStateEnum State { get; set; } = ScriptStateEnum.NotLoaded;

        /// <summary>
        /// Calls since the server started, for requests and responses.
        /// </summary>
        public long Invocations { get; set; } = 0;

        /// <summary>
        /// Calls that failed since the server started.
        /// </summary>
        public long Failures { get; set; } = 0;

        /// <summary>
        /// Short description of the last failure, or null. The server log has the details.
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// When the last failure happened (UTC), or null.
        /// </summary>
        public DateTime? LastErrorUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ScriptStatus()
        {
        }

        /// <summary>
        /// Instantiate for a script that has not run.
        /// </summary>
        /// <param name="settings">Settings of the script. Cannot be null.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public ScriptStatus(ScriptSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            Name = settings.Name;
            Language = settings.Language;
            File = settings.File;
            OnRequest = settings.OnRequest;
            OnResponse = settings.OnResponse;
            OnFailure = settings.OnFailure;
        }

        #endregion
    }
}
