#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Settings for TCP session history (v7, F11): one record per connection accepted on a TCP listener, written when it
    /// closes. Which connections are recorded is decided by the TCP history policy (the TCP endpoint's <c>History</c>,
    /// then <c>Listeners.Tcp[].History</c>, then record everything). Records are written by a background writer with the
    /// request history batch settings (<see cref="RequestHistorySettings.BatchSize"/>,
    /// <see cref="RequestHistorySettings.BatchMaxWaitMs"/>, <see cref="RequestHistorySettings.QueueCapacity"/>), and
    /// retention runs every <see cref="RequestHistorySettings.CleanupIntervalSeconds"/>.
    /// </summary>
    public class TcpSessionHistorySettings
    {
        #region Public-Members

        /// <summary>
        /// Enable or disable TCP session history. Applies at once: off, no session records are written whatever the TCP
        /// history policies say; the live sessions table still works.
        /// Default is true.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Retention period in days. Records that closed longer ago than this are deleted at the next cleanup.
        /// Default is 7. Minimum is 0 (keep records until deleted). Maximum is 3650. Values are clamped.
        /// </summary>
        public int RetentionDays
        {
            get => _RetentionDays;
            set => _RetentionDays = Math.Clamp(value, 0, 3650);
        }

        #endregion

        #region Private-Members

        private int _RetentionDays = 7;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public TcpSessionHistorySettings()
        {
        }

        #endregion
    }
}
