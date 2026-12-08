namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Threading;

    /// <summary>
    /// Per-second count and maximum, lock free, for the request path of the stubs. Slots are indexed by the Unix second
    /// modulo 4096 and reset when a new second claims them, so a count can lose an increment that races the reset (only
    /// on the first request of a second). Thread safe.
    /// </summary>
    public sealed class SecondRing
    {
        #region Private-Members

        private const int _Size = 4096;
        private const long _Mask = _Size - 1;
        private readonly long[] _Seconds = new long[_Size];
        private readonly long[] _Counts = new long[_Size];
        private readonly long[] _Max = new long[_Size];

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create an empty ring.
        /// </summary>
        public SecondRing()
        {
            for (int i = 0; i < _Size; i++) _Seconds[i] = -1;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one event in a second and raise that second's maximum.
        /// </summary>
        /// <param name="second">Unix second. Minimum 0.</param>
        /// <param name="value">Value for the maximum (for example microseconds). Minimum 0.</param>
        public void Record(long second, long value)
        {
            int i = (int)(second & _Mask);
            long tag = Volatile.Read(ref _Seconds[i]);
            if (tag != second && Interlocked.CompareExchange(ref _Seconds[i], second, tag) == tag)
            {
                Interlocked.Exchange(ref _Counts[i], 0);
                Interlocked.Exchange(ref _Max[i], 0);
            }

            Interlocked.Increment(ref _Counts[i]);
            long current = Volatile.Read(ref _Max[i]);
            while (value > current)
            {
                long prior = Interlocked.CompareExchange(ref _Max[i], value, current);
                if (prior == current) break;
                current = prior;
            }
        }

        /// <summary>
        /// The count of a second, or 0 when the slot holds another second.
        /// </summary>
        /// <param name="second">Unix second.</param>
        /// <returns>Count.</returns>
        public long Count(long second)
        {
            int i = (int)(second & _Mask);
            return Volatile.Read(ref _Seconds[i]) == second ? Volatile.Read(ref _Counts[i]) : 0;
        }

        /// <summary>
        /// The maximum of a second, or 0 when the slot holds another second.
        /// </summary>
        /// <param name="second">Unix second.</param>
        /// <returns>Maximum.</returns>
        public long Max(long second)
        {
            int i = (int)(second & _Mask);
            return Volatile.Read(ref _Seconds[i]) == second ? Volatile.Read(ref _Max[i]) : 0;
        }

        /// <summary>
        /// The Unix second of a UTC time.
        /// </summary>
        /// <param name="utc">Time (UTC).</param>
        /// <returns>Seconds since 1970-01-01 UTC.</returns>
        public static long UnixSecond(DateTime utc)
        {
            return (utc.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerSecond;
        }

        /// <summary>
        /// The UTC start of a Unix second.
        /// </summary>
        /// <param name="second">Unix second.</param>
        /// <returns>Time (UTC).</returns>
        public static DateTime FromUnixSecond(long second)
        {
            return new DateTime(DateTime.UnixEpoch.Ticks + second * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        }

        #endregion
    }
}
