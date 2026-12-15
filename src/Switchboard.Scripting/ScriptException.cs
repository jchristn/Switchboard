#nullable enable

namespace Switchboard.Scripting
{
    using System;

    /// <summary>
    /// A script failed, or returned something Switchboard cannot use. The message can contain what the script put in its
    /// own error, so it goes to the server log and the management API, never to clients.
    /// </summary>
    public class ScriptException : Exception
    {
        #region Public-Members

        /// <summary>
        /// What went wrong, as reported in metrics: <c>error</c>, <c>timeout</c>, or <c>invalid_result</c>.
        /// </summary>
        public string Outcome { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="outcome">What went wrong: <c>error</c>, <c>timeout</c>, or <c>invalid_result</c>.</param>
        /// <param name="message">Message.</param>
        /// <param name="innerException">Cause; may be null.</param>
        public ScriptException(string outcome, string message, Exception? innerException = null) : base(message, innerException)
        {
            Outcome = outcome;
        }

        #endregion
    }
}
