#nullable enable

namespace Switchboard.Core.Analytics
{
    /// <summary>
    /// The counts of one <see cref="AnalyticsOpenTracker"/> key read by a drain: open now, the exact peak, and the opens
    /// and closes since the previous drain. Immutable.
    /// </summary>
    public sealed class AnalyticsOpenSnapshot
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public AnalyticsOpenKey Key { get; }

        /// <summary>
        /// Open at the drain.
        /// </summary>
        public long Current { get; }

        /// <summary>
        /// The most open at once since the previous drain.
        /// </summary>
        public long Peak { get; }

        /// <summary>
        /// Opens since the previous drain.
        /// </summary>
        public long Opened { get; }

        /// <summary>
        /// Closes since the previous drain.
        /// </summary>
        public long Closed { get; }

        /// <summary>
        /// Whether opens and closes are both counted for the key (false when only opens can be observed, so
        /// <see cref="Current"/>, <see cref="Peak"/>, and <see cref="Closed"/> mean nothing).
        /// </summary>
        public bool TracksOpen { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="current">Open now.</param>
        /// <param name="peak">Peak.</param>
        /// <param name="opened">Opens.</param>
        /// <param name="closed">Closes.</param>
        /// <param name="tracksOpen">Whether opens and closes are both counted.</param>
        public AnalyticsOpenSnapshot(AnalyticsOpenKey key, long current, long peak, long opened, long closed, bool tracksOpen = true)
        {
            Key = key;
            Current = current;
            Peak = peak;
            Opened = opened;
            Closed = closed;
            TracksOpen = tracksOpen;
        }

        #endregion
    }
}
