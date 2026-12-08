#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;

    /// <summary>
    /// The in-memory analytics recorder (ANALYTICS.md, What is recorded and Overhead). Records are added to per-series
    /// handles, resolved once per request or connection; a flusher drains the recorder into rollups. With recording
    /// off, every record call is one volatile read and a return. Thread-safe.
    /// <para>
    /// Past <c>Analytics.MaxSeries</c> series, a new series is folded into <c>(other)</c> for its endpoint, TCP
    /// endpoint, and origin (<see cref="AnalyticsSeriesKey.Fold"/>); <see cref="OverflowedSeries"/> counts how many
    /// distinct series were folded. Setup keys and counters have the same cap of their own.
    /// </para>
    /// </summary>
    public sealed class AnalyticsRecorder
    {
        #region Public-Members

        /// <summary>
        /// Whether recording is on. Reading it is one volatile read.
        /// </summary>
        public bool Enabled
        {
            get { return _Enabled; }
            set { _Enabled = value; }
        }

        /// <summary>
        /// Stripes per series, a power of two.
        /// </summary>
        public int Stripes
        {
            get { return _Stripes; }
        }

        /// <summary>
        /// Most series kept before new ones fold into <c>(other)</c>.
        /// </summary>
        public int MaxSeries
        {
            get { return Volatile.Read(ref _MaxSeries); }
            set { Volatile.Write(ref _MaxSeries, Math.Max(1, value)); }
        }

        /// <summary>
        /// Number of series handles.
        /// </summary>
        public int SeriesCount
        {
            get { return _Series.Count; }
        }

        /// <summary>
        /// Number of distinct series, setup keys, and counter keys that were folded into <c>(other)</c> since start.
        /// </summary>
        public long OverflowedSeries
        {
            get { return Interlocked.Read(ref _Overflowed); }
        }

        /// <summary>
        /// Estimated heap bytes held by the series stripes.
        /// </summary>
        public long EstimatedBytes
        {
            get
            {
                long stripes = 0;
                foreach (AnalyticsSeriesHandle handle in _Series.Values) stripes += handle.AllocatedStripes;
                return stripes * AnalyticsStripe.EstimatedBytes;
            }
        }

        /// <summary>
        /// The path filter compiled from <c>Analytics.ExcludePaths</c>.
        /// </summary>
        public AnalyticsPathFilter PathFilter
        {
            get { return Volatile.Read(ref _PathFilter); }
        }

        /// <summary>
        /// Values kept per sketch (hosts and client values per listener and endpoint between flushes). Stored buckets
        /// keep the top <see cref="AnalyticsDimensionKinds.Cap"/> of them.
        /// </summary>
        public const int SketchCapacity = 256;

        /// <summary>
        /// Most sketches (dimension kind, listener, endpoint) kept; past it, new ones share the listener's
        /// <c>(other)</c> endpoint.
        /// </summary>
        public const int MaxSketches = 4096;

        /// <summary>
        /// Whether client identities (address, user agent, credential) are counted and kept on slow requests
        /// (<c>Analytics.CaptureClients</c>).
        /// </summary>
        public bool CaptureClients
        {
            get { return _CaptureClients; }
        }

        /// <summary>
        /// The slow request threshold, milliseconds (<c>Analytics.SlowRequestThresholdMs</c>).
        /// </summary>
        public int SlowRequestThresholdMs
        {
            get { return Volatile.Read(ref _SlowRequestThresholdMs); }
        }

        /// <summary>
        /// Most slow requests taken per minute (<c>Analytics.SlowRequestMaxPerMinute</c>).
        /// </summary>
        public int SlowRequestMaxPerMinute
        {
            get { return Volatile.Read(ref _SlowRequestMaxPerMinute); }
        }

        /// <summary>
        /// Body size from which a body counts as large (<c>Analytics.LargeBodyThresholdBytes</c>).
        /// </summary>
        public long LargeBodyThresholdBytes
        {
            get { return Interlocked.Read(ref _LargeBodyThresholdBytes); }
        }

        /// <summary>
        /// Slow requests captured and not written yet.
        /// </summary>
        public AnalyticsSlowRequestRing SlowRequests
        {
            get { return _SlowRequests; }
        }

        /// <summary>
        /// Open client connections per listener and protocol (gauges <c>ConnectionsOpen</c>, <c>ConnectionsPeak</c>,
        /// <c>ConnectionsOpened</c>, <c>ConnectionsClosed</c>). Counted whether or not recording is on.
        /// </summary>
        public AnalyticsOpenTracker Connections
        {
            get { return _Connections; }
        }

        /// <summary>
        /// Open WebSocket tunnels per listener and endpoint (gauge <c>WebSocketTunnelsOpen</c>).
        /// </summary>
        public AnalyticsOpenTracker WebSocketTunnels
        {
            get { return _WebSocketTunnels; }
        }

        /// <summary>
        /// Open server-sent event streams per listener and endpoint (gauge <c>SseStreamsOpen</c>).
        /// </summary>
        public AnalyticsOpenTracker SseStreams
        {
            get { return _SseStreams; }
        }

        /// <summary>
        /// Requests and TCP connections in flight per listener and endpoint (or TCP endpoint), for each series'
        /// peak concurrency.
        /// </summary>
        public AnalyticsOpenTracker InFlight
        {
            get { return _InFlight; }
        }

        /// <summary>
        /// Records ended per second over the last <see cref="AnalyticsLiveRate.WindowSeconds"/> seconds, all listeners (F5).
        /// </summary>
        public double LiveRequestsPerSecond
        {
            get
            {
                double total = 0;
                foreach (AnalyticsLiveRate rate in _LiveRates.Values) total += rate.PerSecond();
                return total;
            }
        }

        #endregion

        #region Private-Members

        private const int MaxAliases = 100000;

        private volatile bool _Enabled;
        private readonly int _Stripes;
        private int _MaxSeries;
        private long _Overflowed = 0;
        private AnalyticsPathFilter _PathFilter = new AnalyticsPathFilter(null);
        private string _PathFilterSignature = "";

        private readonly object _RegisterLock = new object();
        private readonly ConcurrentDictionary<AnalyticsSeriesKey, AnalyticsSeriesHandle> _Series = new ConcurrentDictionary<AnalyticsSeriesKey, AnalyticsSeriesHandle>();
        private readonly ConcurrentDictionary<AnalyticsSeriesKey, AnalyticsSeriesHandle> _SeriesAliases = new ConcurrentDictionary<AnalyticsSeriesKey, AnalyticsSeriesHandle>();
        private readonly ConcurrentDictionary<AnalyticsSetupKey, AnalyticsSetupHandle> _Setup = new ConcurrentDictionary<AnalyticsSetupKey, AnalyticsSetupHandle>();
        private readonly ConcurrentDictionary<AnalyticsSetupKey, AnalyticsSetupHandle> _SetupAliases = new ConcurrentDictionary<AnalyticsSetupKey, AnalyticsSetupHandle>();
        private readonly ConcurrentDictionary<AnalyticsCounterKey, AnalyticsCounterHandle> _Counters = new ConcurrentDictionary<AnalyticsCounterKey, AnalyticsCounterHandle>();
        private readonly ConcurrentDictionary<AnalyticsCounterKey, AnalyticsCounterHandle> _CounterAliases = new ConcurrentDictionary<AnalyticsCounterKey, AnalyticsCounterHandle>();
        private readonly ConcurrentDictionary<AnalyticsCounterKey, AnalyticsDimensionHandle> _Dimensions = new ConcurrentDictionary<AnalyticsCounterKey, AnalyticsDimensionHandle>();
        private readonly ConcurrentDictionary<AnalyticsCounterKey, AnalyticsSketch> _Sketches = new ConcurrentDictionary<AnalyticsCounterKey, AnalyticsSketch>();
        private readonly AnalyticsSlowRequestRing _SlowRequests = new AnalyticsSlowRequestRing();
        private readonly AnalyticsOpenTracker _Connections = new AnalyticsOpenTracker();
        private readonly AnalyticsOpenTracker _WebSocketTunnels = new AnalyticsOpenTracker();
        private readonly AnalyticsOpenTracker _SseStreams = new AnalyticsOpenTracker();
        private readonly AnalyticsOpenTracker _InFlight = new AnalyticsOpenTracker();
        private volatile bool _CaptureClients = true;
        private int _SlowRequestThresholdMs = 1000;
        private int _SlowRequestMaxPerMinute = 60;
        private long _LargeBodyThresholdBytes = 1048576;
        private readonly ConcurrentDictionary<string, AnalyticsLiveRate> _LiveRates = new ConcurrentDictionary<string, AnalyticsLiveRate>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the given settings.
        /// </summary>
        /// <param name="settings">Analytics settings; null uses the defaults.</param>
        public AnalyticsRecorder(AnalyticsSettings? settings)
        {
            AnalyticsSettings s = settings ?? new AnalyticsSettings();
            _Stripes = s.ResolveStripes();
            ApplySettings(s);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Convert a <see cref="Stopwatch"/> tick count to microseconds.
        /// </summary>
        /// <param name="ticks">Stopwatch ticks.</param>
        /// <returns>Microseconds.</returns>
        public static long TicksToMicroseconds(long ticks)
        {
            if (ticks <= 0) return 0;
            if (Stopwatch.Frequency == 1000000L) return ticks;
            if (Stopwatch.Frequency == 1000000000L) return ticks / 1000L;
            return (long)(ticks * (1000000.0 / Stopwatch.Frequency));
        }

        /// <summary>
        /// Take the runtime-editable settings: <c>Enable</c>, <c>MaxSeries</c>, and <c>ExcludePaths</c>. The stripe
        /// count is fixed at construction.
        /// </summary>
        /// <param name="settings">Analytics settings.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="settings"/> is null.</exception>
        public void ApplySettings(AnalyticsSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            _Enabled = settings.Enable;
            MaxSeries = settings.MaxSeries;
            _CaptureClients = settings.CaptureClients;
            Volatile.Write(ref _SlowRequestThresholdMs, settings.SlowRequestThresholdMs);
            Volatile.Write(ref _SlowRequestMaxPerMinute, settings.SlowRequestMaxPerMinute);
            Interlocked.Exchange(ref _LargeBodyThresholdBytes, settings.LargeBodyThresholdBytes);
            string signature = String.Join("\n", settings.ExcludePaths);
            if (!String.Equals(signature, _PathFilterSignature, StringComparison.Ordinal))
            {
                Volatile.Write(ref _PathFilter, new AnalyticsPathFilter(settings.ExcludePaths));
                _PathFilterSignature = signature;
            }
        }

        /// <summary>
        /// Resolve the handle of a series, creating it on first use (folded into <c>(other)</c> past the cap).
        /// </summary>
        /// <param name="key">Series key.</param>
        /// <returns>Handle, or null when recording is off.</returns>
        public AnalyticsSeriesHandle? Resolve(in AnalyticsSeriesKey key)
        {
            if (!_Enabled) return null;
            if (_Series.TryGetValue(key, out AnalyticsSeriesHandle? handle)) return handle;
            if (_SeriesAliases.TryGetValue(key, out handle)) return handle;
            return Register(key);
        }

        /// <summary>
        /// Record one request or connection in a series. See <see cref="AnalyticsSeriesHandle.Record(long, long, long, long, long, long)"/>.
        /// </summary>
        /// <param name="key">Series key.</param>
        /// <param name="totalUs">Total time, microseconds.</param>
        /// <param name="ttfbUs">Time to first byte, microseconds.</param>
        /// <param name="originUs">Origin time, microseconds, or -1.</param>
        /// <param name="overheadUs">Gateway overhead, microseconds, or -1.</param>
        /// <param name="bytesIn">Bytes in.</param>
        /// <param name="bytesOut">Bytes out.</param>
        public void Record(in AnalyticsSeriesKey key, long totalUs, long ttfbUs, long originUs, long overheadUs, long bytesIn, long bytesOut)
        {
            if (!_Enabled) return;
            AnalyticsSeriesHandle? handle = Resolve(key);
            handle?.Record(totalUs, ttfbUs, originUs, overheadUs, bytesIn, bytesOut);
        }

        /// <summary>
        /// Record one request or TCP connection with the number in flight in its scope when it started (see
        /// <see cref="AnalyticsSeriesHandle.Record(long, long, long, long, long, long, long)"/>).
        /// </summary>
        /// <param name="key">Series key.</param>
        /// <param name="totalUs">Total time, microseconds.</param>
        /// <param name="ttfbUs">Time to first byte, microseconds.</param>
        /// <param name="originUs">Origin time, microseconds; below 0 when no origin answered.</param>
        /// <param name="overheadUs">Overhead, microseconds; below 0 when not measured.</param>
        /// <param name="bytesIn">Request body bytes.</param>
        /// <param name="bytesOut">Response body bytes.</param>
        /// <param name="concurrent">In flight at start; 0 when not counted.</param>
        public void Record(in AnalyticsSeriesKey key, long totalUs, long ttfbUs, long originUs, long overheadUs, long bytesIn, long bytesOut, long concurrent)
        {
            if (!_Enabled) return;
            AnalyticsSeriesHandle? handle = Resolve(key);
            handle?.Record(totalUs, ttfbUs, originUs, overheadUs, bytesIn, bytesOut, concurrent);
        }

        /// <summary>
        /// Record one measured connection setup.
        /// </summary>
        /// <param name="key">Setup key.</param>
        /// <param name="micros">Duration, microseconds.</param>
        public void RecordSetup(in AnalyticsSetupKey key, long micros)
        {
            if (!_Enabled) return;
            ResolveSetup(key).Record(micros);
        }

        /// <summary>
        /// Count one connection setup that could not be measured (an HTTP/3 origin connection).
        /// </summary>
        /// <param name="key">Setup key.</param>
        public void RecordSetupUnmeasured(in AnalyticsSetupKey key)
        {
            if (!_Enabled) return;
            ResolveSetup(key).RecordUnmeasured();
        }

        /// <summary>
        /// Add to a named counter.
        /// </summary>
        /// <param name="key">Counter key.</param>
        /// <param name="delta">Amount; 1 by default.</param>
        public void AddCounter(in AnalyticsCounterKey key, long delta = 1)
        {
            if (!_Enabled) return;
            if (!_Counters.TryGetValue(key, out AnalyticsCounterHandle? handle) && !_CounterAliases.TryGetValue(key, out handle))
                handle = RegisterCounter(key);
            handle.Add(delta);
        }

        /// <summary>
        /// Add to a dimension count, by the status class of the requests counted. Dimension kinds have bounded values,
        /// so they are not capped.
        /// </summary>
        /// <param name="key">Dimension key (name is the kind, value the counted value).</param>
        /// <param name="statusClass">Status class of the requests (for <see cref="AnalyticsDimensionKinds.GrpcStatus"/>,
        /// <see cref="AnalyticsClassifier.GrpcStatusClass"/>).</param>
        /// <param name="delta">Amount; 1 by default.</param>
        public void AddDimension(in AnalyticsCounterKey key, StatusClassEnum statusClass, long delta = 1)
        {
            if (!_Enabled) return;
            if (!_Dimensions.TryGetValue(key, out AnalyticsDimensionHandle? handle))
                handle = _Dimensions.GetOrAdd(key, k => new AnalyticsDimensionHandle(k));
            handle.Add(statusClass, delta);
        }

        /// <summary>
        /// Count a value of a dimension kept by a bounded sketch (<see cref="AnalyticsDimensionKinds.Host"/> and the client
        /// kinds), per listener and endpoint. Client kinds are counted only while <see cref="CaptureClients"/> is on.
        /// Counting a value the sketch already holds allocates nothing.
        /// </summary>
        /// <param name="kind">Dimension kind.</param>
        /// <param name="listener">Listener identifier.</param>
        /// <param name="endpoint">Endpoint identifier, or null.</param>
        /// <param name="value">Value; null or empty is ignored.</param>
        /// <param name="statusClass">Status class of the request.</param>
        public void AddSketch(string kind, string? listener, string? endpoint, string? value, StatusClassEnum statusClass)
        {
            if (!_Enabled || String.IsNullOrEmpty(value)) return;
            if (!_CaptureClients && AnalyticsDimensionKinds.IsClient(kind)) return;
            AnalyticsCounterKey key = new AnalyticsCounterKey(kind, listener, endpoint, null, null, null);
            if (!_Sketches.TryGetValue(key, out AnalyticsSketch? sketch))
            {
                if (_Sketches.Count >= MaxSketches) key = new AnalyticsCounterKey(kind, listener, AnalyticsSeriesKey.Other, null, null, null);
                sketch = _Sketches.GetOrAdd(key, k => new AnalyticsSketch(SketchCapacity));
            }
            sketch.Offer(value, statusClass);
        }

        /// <summary>
        /// Whether a time reaches the slow request threshold (and slow requests are taken at all).
        /// </summary>
        /// <param name="milliseconds">Total time (TCP: time to origin connected), milliseconds.</param>
        /// <returns>True when slow.</returns>
        public bool IsSlow(double milliseconds)
        {
            return _Enabled && Volatile.Read(ref _SlowRequestMaxPerMinute) > 0 && milliseconds >= Volatile.Read(ref _SlowRequestThresholdMs);
        }

        /// <summary>
        /// Keep a slow request until the next flush, subject to <see cref="SlowRequestMaxPerMinute"/>. The client address
        /// is cleared while <see cref="CaptureClients"/> is off.
        /// </summary>
        /// <param name="request">Slow request.</param>
        /// <param name="nowUtc">Current time, UTC.</param>
        /// <returns>True when kept.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="request"/> is null.</exception>
        public bool AddSlowRequest(SlowRequest request, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!_Enabled) return false;
            if (!_CaptureClients) request.ClientIp = null;
            return _SlowRequests.TryAdd(request, nowUtc, Volatile.Read(ref _SlowRequestMaxPerMinute));
        }

        /// <summary>
        /// Move the slow requests kept since the last drain into a list, oldest first.
        /// </summary>
        /// <param name="target">List to add to.</param>
        /// <returns>Requests moved.</returns>
        public int DrainSlowRequests(List<SlowRequest> target)
        {
            return _SlowRequests.Drain(target);
        }

        /// <summary>
        /// Drain everything recorded since the last drain.
        /// </summary>
        /// <returns>The drained rollups.</returns>
        public AnalyticsRollupSet Drain()
        {
            return Collect(true);
        }

        /// <summary>
        /// Read everything recorded since the last drain, without draining it.
        /// </summary>
        /// <returns>The rollups.</returns>
        public AnalyticsRollupSet Snapshot()
        {
            return Collect(false);
        }

        /// <summary>
        /// Records ended per second on one listener over the last <see cref="AnalyticsLiveRate.WindowSeconds"/> seconds (F5).
        /// </summary>
        /// <param name="listenerId">Listener identifier (case-insensitive).</param>
        /// <returns>Records per second; 0 for a listener with no records.</returns>
        public double LiveListenerRequestsPerSecond(string listenerId)
        {
            if (String.IsNullOrEmpty(listenerId)) return 0;
            return _LiveRates.TryGetValue(listenerId, out AnalyticsLiveRate? rate) ? rate.PerSecond() : 0;
        }

        #endregion

        #region Private-Methods

        private AnalyticsSeriesHandle Register(AnalyticsSeriesKey key)
        {
            lock (_RegisterLock)
            {
                if (_Series.TryGetValue(key, out AnalyticsSeriesHandle? handle)) return handle;
                if (_SeriesAliases.TryGetValue(key, out handle)) return handle;

                if (_Series.Count < MaxSeries)
                {
                    handle = new AnalyticsSeriesHandle(key, _Stripes) { Live = LiveRateFor(key.Listener) };
                    _Series[key] = handle;
                    return handle;
                }

                AnalyticsSeriesKey folded = key.Fold();
                if (!_Series.TryGetValue(folded, out handle))
                {
                    handle = new AnalyticsSeriesHandle(folded, _Stripes) { Live = LiveRateFor(folded.Listener) };
                    _Series[folded] = handle;
                }
                if (!folded.Equals(key))
                {
                    Interlocked.Increment(ref _Overflowed);
                    if (_SeriesAliases.Count < MaxAliases) _SeriesAliases[key] = handle;
                }
                return handle;
            }
        }

        // One live rate per listener; a series handle counts into its listener's rate.
        private AnalyticsLiveRate LiveRateFor(string listener)
        {
            return _LiveRates.GetOrAdd(listener ?? AnalyticsSeriesKey.None, l => new AnalyticsLiveRate());
        }

        private AnalyticsSetupHandle ResolveSetup(AnalyticsSetupKey key)
        {
            if (_Setup.TryGetValue(key, out AnalyticsSetupHandle? handle)) return handle;
            if (_SetupAliases.TryGetValue(key, out handle)) return handle;
            lock (_RegisterLock)
            {
                if (_Setup.TryGetValue(key, out handle)) return handle;
                if (_SetupAliases.TryGetValue(key, out handle)) return handle;
                if (_Setup.Count < MaxSeries)
                {
                    handle = new AnalyticsSetupHandle(key);
                    _Setup[key] = handle;
                    return handle;
                }

                AnalyticsSetupKey folded = key.Fold();
                if (!_Setup.TryGetValue(folded, out handle))
                {
                    handle = new AnalyticsSetupHandle(folded);
                    _Setup[folded] = handle;
                }
                if (!folded.Equals(key))
                {
                    Interlocked.Increment(ref _Overflowed);
                    if (_SetupAliases.Count < MaxAliases) _SetupAliases[key] = handle;
                }
                return handle;
            }
        }

        private AnalyticsCounterHandle RegisterCounter(AnalyticsCounterKey key)
        {
            lock (_RegisterLock)
            {
                if (_Counters.TryGetValue(key, out AnalyticsCounterHandle? handle)) return handle;
                if (_CounterAliases.TryGetValue(key, out handle)) return handle;
                if (_Counters.Count < MaxSeries)
                {
                    handle = new AnalyticsCounterHandle(key);
                    _Counters[key] = handle;
                    return handle;
                }

                AnalyticsCounterKey folded = key.Fold();
                if (!_Counters.TryGetValue(folded, out handle))
                {
                    handle = new AnalyticsCounterHandle(folded);
                    _Counters[folded] = handle;
                }
                if (!folded.Equals(key))
                {
                    Interlocked.Increment(ref _Overflowed);
                    if (_CounterAliases.Count < MaxAliases) _CounterAliases[key] = handle;
                }
                return handle;
            }
        }

        private AnalyticsRollupSet Collect(bool reset)
        {
            AnalyticsRollupSet set = new AnalyticsRollupSet();
            foreach (AnalyticsSeriesHandle handle in _Series.Values)
            {
                AnalyticsSeriesRollup? rollup = handle.Collect(reset);
                if (rollup != null) set.Series[handle.Key] = rollup;
            }
            foreach (AnalyticsSetupHandle handle in _Setup.Values)
            {
                AnalyticsSetupRollup? rollup = handle.Collect(reset);
                if (rollup != null) set.Setup[handle.Key] = rollup;
            }
            foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsCounterHandle> kvp in _Counters)
            {
                long value = kvp.Value.Collect(reset);
                if (value != 0) set.Counters[kvp.Key] = value;
            }
            foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsDimensionHandle> kvp in _Dimensions)
            {
                AnalyticsDimensionCount? value = kvp.Value.Collect(reset);
                if (value != null) set.Dimensions[kvp.Key] = value;
            }
            foreach (KeyValuePair<AnalyticsCounterKey, AnalyticsSketch> kvp in _Sketches)
            {
                List<KeyValuePair<string, AnalyticsDimensionCount>> top = reset ? kvp.Value.Drain() : kvp.Value.Top();
                AnalyticsCounterKey k = kvp.Key;
                foreach (KeyValuePair<string, AnalyticsDimensionCount> v in top)
                    set.AddDimension(new AnalyticsCounterKey(k.Name, k.Listener, k.Endpoint, k.TcpEndpoint, k.Origin, v.Key), v.Value);
            }
            return set;
        }

        #endregion
    }
}
