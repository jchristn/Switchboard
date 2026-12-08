#nullable enable

namespace Switchboard.Core.Services
{
    using System;

    /// <summary>
    /// When the history retention cleanups (request history, TCP session history, management history) first run. The
    /// first run comes shortly after startup rather than a whole cleanup interval later, so an instance restarted with
    /// a large backlog trims it promptly; it is jittered so instances started together do not clean up at the same
    /// moment. Later runs follow the cleanup interval. Thread-safe.
    /// </summary>
    public static class HistoryCleanupSchedule
    {
        #region Public-Members

        /// <summary>
        /// Shortest delay before the first cleanup after startup.
        /// </summary>
        public static readonly TimeSpan FirstRunDelay = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Largest random delay added to <see cref="FirstRunDelay"/>.
        /// </summary>
        public static readonly TimeSpan FirstRunJitter = TimeSpan.FromSeconds(30);

        #endregion

        #region Private-Members

        private static readonly Random _Random = Random.Shared;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Delay before the first cleanup: <see cref="FirstRunDelay"/> plus a random part of <see cref="FirstRunJitter"/>,
        /// and never more than the cleanup interval.
        /// </summary>
        /// <param name="interval">Cleanup interval.</param>
        /// <param name="random">Random source; null uses a shared one.</param>
        /// <returns>Delay, zero or more.</returns>
        public static TimeSpan FirstDelay(TimeSpan interval, Random? random = null)
        {
            Random rng = random ?? _Random;
            TimeSpan delay = FirstRunDelay + TimeSpan.FromMilliseconds(rng.NextDouble() * FirstRunJitter.TotalMilliseconds);
            if (delay > interval) delay = interval;
            if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
            return delay;
        }

        #endregion
    }
}
