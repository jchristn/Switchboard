#nullable enable

namespace Switchboard.Core.Scripting
{
    using System.Collections.Generic;

    /// <summary>
    /// State of scripting on this instance (<c>GET /scripts</c>). Added in 7.5.0.
    /// </summary>
    public class ScriptingStatus
    {
        #region Public-Members

        /// <summary>
        /// True when this instance can run scripts. False in an application that embeds Switchboard without the
        /// <c>Switchboard.Scripting</c> package, and when no script is configured.
        /// </summary>
        public bool Available { get; set; } = false;

        /// <summary>
        /// The interpreters in use. Never null.
        /// </summary>
        public List<ScriptLanguageStatus> Languages
        {
            get => _Languages;
            set => _Languages = value ?? new List<ScriptLanguageStatus>();
        }

        /// <summary>
        /// The configured scripts. Never null.
        /// </summary>
        public List<ScriptStatus> Scripts
        {
            get => _Scripts;
            set => _Scripts = value ?? new List<ScriptStatus>();
        }

        #endregion

        #region Private-Members

        private List<ScriptLanguageStatus> _Languages = new List<ScriptLanguageStatus>();
        private List<ScriptStatus> _Scripts = new List<ScriptStatus>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate without scripts.
        /// </summary>
        public ScriptingStatus()
        {
        }

        #endregion
    }
}
