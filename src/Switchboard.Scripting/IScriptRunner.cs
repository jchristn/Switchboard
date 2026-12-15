#nullable enable

namespace Switchboard.Scripting
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Runs the scripts of one language. To add a language, add a <see cref="ScriptLanguageEnum"/> value, its settings in
    /// <see cref="ScriptingSettings"/>, and an implementation of this interface in <see cref="ScriptRunnerFactory"/>.
    /// Implementations are thread safe.
    /// </summary>
    internal interface IScriptRunner : IDisposable
    {
        string? InterpreterVersion { get; }

        Task StartAsync(CancellationToken token);

        Task<ScriptRunResult> LoadAsync(string file, CancellationToken token);

        Task<ScriptRunResult> RunAsync(string file, string input, CancellationToken token);
    }
}
