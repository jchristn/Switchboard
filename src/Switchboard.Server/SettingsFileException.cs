namespace Switchboard.Server
{
    using System;

    /// <summary>
    /// A settings file that cannot be read, parsed, or used (7.4.0). The message names the file and the problem.
    /// </summary>
    public class SettingsFileException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        public SettingsFileException(string message) : base(message)
        {
        }

        /// <summary>
        /// Instantiate with the exception that caused it.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="inner">Cause.</param>
        public SettingsFileException(string message, Exception inner) : base(message, inner)
        {
        }

        #endregion
    }
}
