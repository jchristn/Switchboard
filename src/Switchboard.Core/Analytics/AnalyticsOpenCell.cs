#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Threading;

    /// <summary>
    /// The counts of one <see cref="AnalyticsOpenTracker"/> key: open now, the exact peak since the last drain (raised on
    /// every open), and opens and closes since the last drain. Updated with interlocked operations; thread-safe.
    /// </summary>
    public sealed class AnalyticsOpenCell
    {
        #region Public-Members

        /// <summary>
        /// The cell's key.
        /// </summary>
        public AnalyticsOpenKey Key { get; }

        /// <summary>
        /// Open now. Never below 0.
        /// </summary>
        public long Current
        {
            get { return Interlocked.Read(ref _Current); }
        }

        /// <summary>
        /// The most open at once since the last drain (at least <see cref="Current"/>).
        /// </summary>
        public long Peak
        {
            get
            {
                long peak = Interlocked.Read(ref _Peak);
                long current = Current;
                return current > peak ? current : peak;
            }
        }

        /// <summary>
        /// The most open at once over the last 60 minutes (by minute; at least <see cref="Current"/>): exact for opens
        /// counted with <see cref="Open"/>, else the highest level passed to <see cref="ObserveLevel"/>.
        /// </summary>
        public long PeakLastHour
        {
            get
            {
                long now = MinuteNow();
                long peak = Current;
                for (int i = 0; i < HourSlots; i++)
                {
                    if (now - Volatile.Read(ref _HourMinute[i]) >= HourSlots) continue;
                    long value = Interlocked.Read(ref _HourMax[i]);
                    if (value > peak) peak = value;
                }
                return peak;
            }
        }

        #endregion

        #region Private-Members

        private const int HourSlots = 60;
        private readonly long[] _HourMax = new long[HourSlots];
        private readonly long[] _HourMinute = new long[HourSlots];

        private long _Current = 0;
        private long _Peak = 0;
        private long _Opened = 0;
        private long _Closed = 0;
        private int _TracksOpen = 0;

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsOpenCell(AnalyticsOpenKey key)
        {
            Key = key;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one open.
        /// </summary>
        /// <returns>Open now, this one included.</returns>
        public long Open()
        {
            if (Volatile.Read(ref _TracksOpen) == 0) Volatile.Write(ref _TracksOpen, 1);
            long current = Interlocked.Increment(ref _Current);
            Interlocked.Increment(ref _Opened);
            AnalyticsBucketHistogram.UpdateMax(ref _Peak, current);
            NoteHour(current);
            return current;
        }

        /// <summary>
        /// Note a level read elsewhere (for connections whose opens and closes cannot be counted here), so that
        /// <see cref="PeakLastHour"/> covers it. Changes no count.
        /// </summary>
        /// <param name="level">Open now; below 0 is ignored.</param>
        public void ObserveLevel(long level)
        {
            if (level < 0) return;
            NoteHour(level);
        }

        /// <summary>
        /// Count one close. The open count never goes below 0.
        /// </summary>
        public void Close()
        {
            long current = Interlocked.Decrement(ref _Current);
            if (current < 0) Interlocked.CompareExchange(ref _Current, 0, current);
            Interlocked.Increment(ref _Closed);
        }

        /// <summary>
        /// Count one open whose close cannot be observed (only <see cref="AnalyticsOpenSnapshot.Opened"/> moves).
        /// </summary>
        public void CountOpened()
        {
            Interlocked.Increment(ref _Opened);
        }

        #endregion

        #region Private-Methods

        private static long MinuteNow()
        {
            return Environment.TickCount64 / 60000;
        }

        // Raise the current minute's maximum; a slot left from an older minute starts over.
        private void NoteHour(long value)
        {
            long minute = MinuteNow();
            int slot = (int)(minute % HourSlots);
            if (Volatile.Read(ref _HourMinute[slot]) != minute)
            {
                Interlocked.Exchange(ref _HourMax[slot], value);
                Volatile.Write(ref _HourMinute[slot], minute);
                return;
            }
            AnalyticsBucketHistogram.UpdateMax(ref _HourMax[slot], value);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the counts and restart the interval ones: the peak restarts at the current count, opens and closes at 0.
        /// </summary>
        /// <returns>Snapshot.</returns>
        internal AnalyticsOpenSnapshot Drain()
        {
            long opened = Interlocked.Exchange(ref _Opened, 0);
            long closed = Interlocked.Exchange(ref _Closed, 0);
            long current = Interlocked.Read(ref _Current);
            long peak = Interlocked.Exchange(ref _Peak, current);
            if (current > peak) peak = current;
            return new AnalyticsOpenSnapshot(Key, current, peak, opened, closed, Volatile.Read(ref _TracksOpen) == 1);
        }

        #endregion
    }
}
