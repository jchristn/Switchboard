#nullable enable

namespace Switchboard.Core.Database.Sqlite
{
    using System;
    using System.Threading;
    using Microsoft.Data.Sqlite;

    /// <summary>
    /// A SQLite command that holds the driver's connection gate from creation until it is disposed. The driver
    /// shares one <see cref="SqliteConnection"/>, which is not thread-safe, so every command (and any reader it
    /// opens, which must be disposed first) runs alone on that connection. Disposing releases the gate once.
    /// </summary>
    public class GatedSqliteCommand : SqliteCommand
    {
        #region Private-Members

        private SemaphoreSlim? _Gate;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a gate the caller has already entered.
        /// </summary>
        /// <param name="connection">Connection the command runs on.</param>
        /// <param name="gate">Entered gate, released when the command is disposed.</param>
        /// <exception cref="ArgumentNullException">Thrown when connection or gate is null.</exception>
        public GatedSqliteCommand(SqliteConnection connection, SemaphoreSlim gate)
        {
            ArgumentNullException.ThrowIfNull(connection);
            ArgumentNullException.ThrowIfNull(gate);
            Connection = connection;
            _Gate = gate;
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Dispose the command and release the connection gate.
        /// </summary>
        /// <param name="disposing">True when called from Dispose.</param>
        protected override void Dispose(bool disposing)
        {
            try
            {
                base.Dispose(disposing);
            }
            finally
            {
                SemaphoreSlim? gate = Interlocked.Exchange(ref _Gate, null);
                gate?.Release();
            }
        }

        #endregion
    }
}
