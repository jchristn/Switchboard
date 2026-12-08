namespace Test.Benchmark.Diagnostics
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;

    /// <summary>
    /// What one HTTP stub origin served, for the failure timeline: requests and the slowest handler per second, and every
    /// health check request with its arrival time and handling time. Records nothing until <see cref="Enabled"/> is set.
    /// Thread safe.
    /// </summary>
    public sealed class StubActivity
    {
        #region Public-Members

        /// <summary>
        /// True while recording. Default false.
        /// </summary>
        public bool Enabled
        {
            get { return Volatile.Read(ref _Enabled) == 1; }
            set { Volatile.Write(ref _Enabled, value ? 1 : 0); }
        }

        /// <summary>
        /// Requests per second (count) and the slowest handler in microseconds (max). Never null.
        /// </summary>
        public SecondRing Requests { get; } = new SecondRing();

        #endregion

        #region Private-Members

        private const int _MaxArrivals = 100000;
        private readonly object _Lock = new object();
        private readonly List<HealthArrival> _Arrivals = new List<HealthArrival>();
        private readonly string _OriginId;
        private int _Enabled = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create the activity log of a stub.
        /// </summary>
        /// <param name="originId">Origin identifier.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="originId"/> is null.</exception>
        public StubActivity(string originId)
        {
            _OriginId = originId ?? throw new ArgumentNullException(nameof(originId));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record one request.
        /// </summary>
        /// <param name="startUtc">When the handler started (UTC).</param>
        /// <param name="handleMs">Handler time in milliseconds.</param>
        /// <param name="health">True for a health check request.</param>
        public void Record(DateTime startUtc, double handleMs, bool health)
        {
            if (!Enabled) return;
            Requests.Record(SecondRing.UnixSecond(startUtc), (long)(handleMs * 1000.0));
            if (!health) return;
            lock (_Lock)
            {
                if (_Arrivals.Count >= _MaxArrivals) _Arrivals.RemoveRange(0, _MaxArrivals / 2);
                _Arrivals.Add(new HealthArrival { OriginId = _OriginId, AtUtc = startUtc, HandleMs = handleMs });
            }
        }

        /// <summary>
        /// Health check arrivals from <paramref name="fromUtc"/> to <paramref name="toUtc"/>.
        /// </summary>
        /// <param name="fromUtc">Start (UTC), inclusive.</param>
        /// <param name="toUtc">End (UTC), inclusive.</param>
        /// <returns>Copies, oldest first. Never null.</returns>
        public List<HealthArrival> HealthArrivals(DateTime fromUtc, DateTime toUtc)
        {
            lock (_Lock)
            {
                return _Arrivals.Where(a => a.AtUtc >= fromUtc && a.AtUtc <= toUtc)
                    .Select(a => new HealthArrival { OriginId = a.OriginId, AtUtc = a.AtUtc, HandleMs = a.HandleMs })
                    .ToList();
            }
        }

        #endregion
    }
}
