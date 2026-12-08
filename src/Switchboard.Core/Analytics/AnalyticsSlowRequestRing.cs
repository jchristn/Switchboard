#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// The slow requests an instance captured and has not written yet (../../../archive/V7_ANALYTICS_PLAN.md F8): a fixed-size ring, so
    /// memory stays bounded whatever the database does. At most <c>maxPerMinute</c> are taken per UTC minute; past it,
    /// and when the ring is full (the oldest is then overwritten), the request is counted in <see cref="Dropped"/>.
    /// Thread-safe (one lock).
    /// </summary>
    public sealed class AnalyticsSlowRequestRing
    {
        #region Public-Members

        /// <summary>
        /// Default capacity.
        /// </summary>
        public const int DefaultCapacity = 10000;

        /// <summary>
        /// Most requests held.
        /// </summary>
        public int Capacity
        {
            get { return _Items.Length; }
        }

        /// <summary>
        /// Requests held now.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Lock)
                {
                    return _Count;
                }
            }
        }

        /// <summary>
        /// Requests refused by the per-minute limit, or overwritten in a full ring, since start.
        /// </summary>
        public long Dropped
        {
            get
            {
                lock (_Lock)
                {
                    return _Dropped;
                }
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly SlowRequest?[] _Items;
        private int _Head = 0;
        private int _Count = 0;
        private long _Dropped = 0;
        private long _Minute = -1;
        private int _InMinute = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="capacity">Most requests held, 1 to 1000000.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="capacity"/> is out of range.</exception>
        public AnalyticsSlowRequestRing(int capacity = DefaultCapacity)
        {
            if (capacity < 1 || capacity > 1000000) throw new ArgumentOutOfRangeException(nameof(capacity));
            _Items = new SlowRequest?[capacity];
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Take a slow request, subject to the per-minute limit.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="nowUtc">Current time, UTC (picks the minute).</param>
        /// <param name="maxPerMinute">Most taken per minute; 0 takes none.</param>
        /// <returns>True when taken.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="request"/> is null.</exception>
        public bool TryAdd(SlowRequest request, DateTime nowUtc, int maxPerMinute)
        {
            ArgumentNullException.ThrowIfNull(request);
            long minute = nowUtc.Ticks / TimeSpan.TicksPerMinute;
            lock (_Lock)
            {
                if (minute != _Minute)
                {
                    _Minute = minute;
                    _InMinute = 0;
                }
                if (maxPerMinute <= 0 || _InMinute >= maxPerMinute)
                {
                    _Dropped++;
                    return false;
                }
                _InMinute++;

                if (_Count == _Items.Length)
                {
                    // Full: overwrite the oldest.
                    _Items[_Head] = request;
                    _Head = (_Head + 1) % _Items.Length;
                    _Dropped++;
                    return true;
                }
                _Items[(_Head + _Count) % _Items.Length] = request;
                _Count++;
                return true;
            }
        }

        /// <summary>
        /// Move every held request into a list, oldest first.
        /// </summary>
        /// <param name="target">List to add to.</param>
        /// <returns>Requests moved.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is null.</exception>
        public int Drain(List<SlowRequest> target)
        {
            ArgumentNullException.ThrowIfNull(target);
            lock (_Lock)
            {
                int moved = _Count;
                for (int i = 0; i < _Count; i++)
                {
                    int index = (_Head + i) % _Items.Length;
                    target.Add(_Items[index]!);
                    _Items[index] = null;
                }
                _Head = 0;
                _Count = 0;
                return moved;
            }
        }

        /// <summary>
        /// Discard every held request.
        /// </summary>
        public void Clear()
        {
            lock (_Lock)
            {
                Array.Clear(_Items);
                _Head = 0;
                _Count = 0;
            }
        }

        #endregion
    }
}
