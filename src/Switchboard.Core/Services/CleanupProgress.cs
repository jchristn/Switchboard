#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Globalization;
    using Switchboard.Core.Database;

    /// <summary>
    /// What one history cleanup delete cost, for its log line: statements run, time taken, and time spent waiting
    /// for the history writers, measured from a <see cref="HistoryCleanupPacer"/>'s counters. Not thread-safe; one
    /// per delete.
    /// </summary>
    internal class CleanupProgress
    {
        #region Private-Members

        private readonly HistoryCleanupPacer _Pacer;
        private readonly long _Statements;
        private readonly TimeSpan _PressureWait;
        private readonly DateTime _StartedUtc;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start measuring.
        /// </summary>
        /// <param name="pacer">Pacer the delete runs with.</param>
        /// <exception cref="ArgumentNullException">Thrown when pacer is null.</exception>
        internal CleanupProgress(HistoryCleanupPacer pacer)
        {
            _Pacer = pacer ?? throw new ArgumentNullException(nameof(pacer));
            _Statements = pacer.Statements;
            _PressureWait = pacer.PressureWaitTime;
            _StartedUtc = DateTime.UtcNow;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Log suffix, for example " in 412 statements over 95.2 s (3.1 s waiting for history writers, chunk size now 640 rows)".
        /// </summary>
        /// <returns>Suffix starting with a space.</returns>
        internal string Describe()
        {
            long statements = _Pacer.Statements - _Statements;
            double seconds = (DateTime.UtcNow - _StartedUtc).TotalSeconds;
            double waited = (_Pacer.PressureWaitTime - _PressureWait).TotalSeconds;
            return " in " + statements.ToString(CultureInfo.InvariantCulture) + " statements over "
                + seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s ("
                + waited.ToString("0.0", CultureInfo.InvariantCulture) + " s waiting for history writers, chunk size now "
                + _Pacer.ChunkSize.ToString(CultureInfo.InvariantCulture) + " rows)";
        }

        #endregion
    }
}
