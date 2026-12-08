#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Threading;

    /// <summary>
    /// Records ended per second over the last few seconds, for <c>GET /analytics/live</c> (F5): a ring of one-second
    /// slots updated with interlocked operations, so counting allocates nothing. A slot is reused once its second has
    /// passed out of the ring; a reader sums the slots whose second is inside the window it asks for.
    /// </summary>
    public sealed class AnalyticsLiveRate
    {
        #region Public-Members

        /// <summary>
        /// Seconds the ring remembers.
        /// </summary>
        public const int Slots = 16;

        /// <summary>
        /// Seconds the live route averages over.
        /// </summary>
        public const int WindowSeconds = 10;

        #endregion

        #region Private-Members

        private readonly long[] _Seconds = new long[Slots];
        private readonly long[] _Counts = new long[Slots];
        private readonly Func<long> _Clock;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="clock">Current time in whole seconds on a monotonic clock; null for <see cref="Environment.TickCount64"/>.</param>
        public AnalyticsLiveRate(Func<long>? clock = null)
        {
            _Clock = clock ?? (() => Environment.TickCount64 / 1000L);
            for (int i = 0; i < Slots; i++) _Seconds[i] = -1;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one record now.
        /// </summary>
        public void Add()
        {
            long second = _Clock();
            int slot = (int)(second & (Slots - 1));
            long stamp = Volatile.Read(ref _Seconds[slot]);
            if (stamp != second && Interlocked.CompareExchange(ref _Seconds[slot], second, stamp) == stamp)
                Interlocked.Exchange(ref _Counts[slot], 0);
            Interlocked.Increment(ref _Counts[slot]);
        }

        /// <summary>
        /// Records per second over the last <paramref name="seconds"/> seconds, the current one included.
        /// </summary>
        /// <param name="seconds">Window, 1 to <see cref="Slots"/> - 1.</param>
        /// <returns>Records per second.</returns>
        public double PerSecond(int seconds = WindowSeconds)
        {
            seconds = Math.Clamp(seconds, 1, Slots - 1);
            long now = _Clock();
            long total = 0;
            for (int i = 0; i < Slots; i++)
            {
                long stamp = Volatile.Read(ref _Seconds[i]);
                if (stamp > now - seconds && stamp <= now) total += Volatile.Read(ref _Counts[i]);
            }
            return (double)total / seconds;
        }

        #endregion
    }
}
