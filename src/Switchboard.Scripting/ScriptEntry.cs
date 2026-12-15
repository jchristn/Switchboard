#nullable enable

namespace Switchboard.Scripting
{
    using System;
    using Switchboard.Core.Scripting;
    using Switchboard.Core.Settings;

    /// <summary>
    /// One script of a running host, with its counters. Thread safe.
    /// </summary>
    internal sealed class ScriptEntry
    {
        #region Public-Members

        internal ScriptSettings Settings { get; }

        internal string File { get; }

        internal IScriptRunner Runner { get; }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly ScriptStatus _Status;

        #endregion

        #region Constructors-and-Factories

        internal ScriptEntry(ScriptSettings settings, string file, IScriptRunner runner)
        {
            Settings = settings;
            File = file;
            Runner = runner;
            _Status = new ScriptStatus(settings);
        }

        #endregion

        #region Internal-Methods

        internal void RecordLoad(string? error)
        {
            lock (_Lock) SetState(error);
        }

        internal void RecordCall(string? error)
        {
            lock (_Lock)
            {
                _Status.Invocations++;
                if (error != null) _Status.Failures++;
                SetState(error);
            }
        }

        internal void RecordCancelled()
        {
            lock (_Lock) _Status.Invocations++;
        }

        internal ScriptStatus GetStatus()
        {
            lock (_Lock)
            {
                return new ScriptStatus(Settings)
                {
                    State = _Status.State,
                    Invocations = _Status.Invocations,
                    Failures = _Status.Failures,
                    LastError = _Status.LastError,
                    LastErrorUtc = _Status.LastErrorUtc
                };
            }
        }

        #endregion

        #region Private-Methods

        private void SetState(string? error)
        {
            _Status.State = error == null ? ScriptStateEnum.Ready : ScriptStateEnum.Failed;
            if (error == null) return;
            _Status.LastError = error;
            _Status.LastErrorUtc = DateTime.UtcNow;
        }

        #endregion
    }
}
