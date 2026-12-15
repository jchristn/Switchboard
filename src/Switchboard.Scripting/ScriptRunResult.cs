#nullable enable

namespace Switchboard.Scripting
{
    using System;

    /// <summary>
    /// Result of one script call, whatever its language.
    /// </summary>
    internal sealed class ScriptRunResult
    {
        #region Public-Members

        internal bool Success { get; init; } = false;

        internal string? Data { get; init; } = null;

        internal string? ConsoleOutput { get; init; } = null;

        internal string? ErrorOutput { get; init; } = null;

        internal Exception? Exception { get; init; } = null;

        #endregion

        #region Constructors-and-Factories

        internal ScriptRunResult()
        {
        }

        #endregion
    }
}
