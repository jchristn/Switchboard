#nullable enable

namespace Switchboard.Core.Scripting
{
    using Switchboard.Core.Settings;

    /// <summary>
    /// State of one interpreter that a script uses. Added in 7.5.0.
    /// </summary>
    public class ScriptLanguageStatus
    {
        #region Public-Members

        /// <summary>
        /// Language.
        /// </summary>
        public ScriptLanguageEnum Language { get; set; } = ScriptLanguageEnum.Python;

        /// <summary>
        /// Version of the interpreter, for example <c>3.14.8</c>. Null until it has started.
        /// </summary>
        public string? Version { get; set; } = null;

        /// <summary>
        /// Interpreter processes, which is how many scripts of this language run at the same time.
        /// </summary>
        public int WorkerCount { get; set; } = 0;

        /// <summary>
        /// Why the interpreter could not be started, or null.
        /// </summary>
        public string? Error { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ScriptLanguageStatus()
        {
        }

        #endregion
    }
}
