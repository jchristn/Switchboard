#nullable enable

namespace Switchboard.Core.Analytics
{
    using System.Collections.Concurrent;
    using System.Collections.Generic;

    /// <summary>
    /// Counts things that open and close (connections, WebSocket tunnels, SSE streams, requests in flight) per listener
    /// and one more dimension, with the exact peak raised on every open (ANALYTICS.md, Gauges: <c>ConnectionsPeak</c>).
    /// It counts whether or not recording is on, so the open counts stay right when recording is switched back on. A
    /// lookup of an existing key allocates nothing. Thread-safe.
    /// </summary>
    public sealed class AnalyticsOpenTracker
    {
        #region Public-Members

        /// <summary>
        /// Most keys kept; past it, new keys share one cell under <c>(other)</c>.
        /// </summary>
        public const int MaxKeys = 10000;

        /// <summary>
        /// Number of keys.
        /// </summary>
        public int Count
        {
            get { return _Cells.Count; }
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<AnalyticsOpenKey, AnalyticsOpenCell> _Cells = new ConcurrentDictionary<AnalyticsOpenKey, AnalyticsOpenCell>();
        private readonly object _Lock = new object();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsOpenTracker()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The cell of a key, created on first use. Keep it to close what was opened.
        /// </summary>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="dimension">Second dimension's value.</param>
        /// <returns>Cell.</returns>
        public AnalyticsOpenCell Cell(string? listener, string? dimension)
        {
            AnalyticsOpenKey key = new AnalyticsOpenKey(listener, dimension);
            if (_Cells.TryGetValue(key, out AnalyticsOpenCell? cell)) return cell;
            lock (_Lock)
            {
                if (_Cells.TryGetValue(key, out cell)) return cell;
                if (_Cells.Count >= MaxKeys) key = new AnalyticsOpenKey(listener, AnalyticsSeriesKey.Other);
                return _Cells.GetOrAdd(key, k => new AnalyticsOpenCell(k));
            }
        }

        /// <summary>
        /// Open now, summed over every key of a listener (or every key when <paramref name="listener"/> is null).
        /// </summary>
        /// <param name="listener">Listener identifier, or null.</param>
        /// <returns>Open count.</returns>
        public long CurrentOf(string? listener)
        {
            long total = 0;
            foreach (AnalyticsOpenCell cell in _Cells.Values)
            {
                if (listener == null || cell.Key.Listener == listener) total += cell.Current;
            }
            return total;
        }

        /// <summary>
        /// Read every key's counts and restart the interval counts (see <see cref="AnalyticsOpenCell"/>). A key, once
        /// used, is always read (an idle one reads 0).
        /// </summary>
        /// <returns>Snapshots.</returns>
        public List<AnalyticsOpenSnapshot> Drain()
        {
            List<AnalyticsOpenSnapshot> result = new List<AnalyticsOpenSnapshot>();
            foreach (AnalyticsOpenCell cell in _Cells.Values)
            {
                result.Add(cell.Drain());
            }
            return result;
        }

        #endregion
    }
}
