#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Measures how much database Switchboard uses for <c>GET /analytics/storage</c> (ANALYTICS.md) and keeps the last
    /// measurement. Nothing here runs on a request path or inside a writer's transaction: a measurement is a series of
    /// short single statements (row counts over time ranges sized to about 50,000 rows each, oldest rows, small row
    /// samples), run in the background at most every <see cref="MinimumInterval"/> (longer when a measurement takes
    /// long). A request is answered from the last measurement with the live settings, and starts a new measurement in
    /// the background when that one is stale; only the very first request waits for one. Thread-safe.
    /// </summary>
    public sealed class AnalyticsStorageService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Shortest time between two measurements.
        /// </summary>
        public static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Delay before the first background measurement after <see cref="Start"/>.
        /// </summary>
        public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Series this instance holds in memory now; null reports 0.
        /// </summary>
        public Func<int>? ActiveSeries { get; set; } = null;

        /// <summary>
        /// Whether this instance measures in the background after the first measurement (the shared gauge sampler,
        /// so several instances on one database do not all measure); null always measures. A request still measures
        /// when the last measurement is stale.
        /// </summary>
        public Func<bool>? MeasureInBackground { get; set; } = null;

        /// <summary>
        /// About how many rows one count statement covers: a table is counted backwards from now in time windows sized
        /// to this many rows. Default 50000. Minimum 1.
        /// </summary>
        public long ChunkRows
        {
            get => Interlocked.Read(ref _ChunkRows);
            set => Interlocked.Exchange(ref _ChunkRows, Math.Max(1, value));
        }

        /// <summary>
        /// The database size of the last measurement; null before the first.
        /// </summary>
        public long? DatabaseBytes
        {
            get
            {
                AnalyticsStorageMeasurement? last = Volatile.Read(ref _Last);
                return last?.DatabaseBytes;
            }
        }

        /// <summary>
        /// The last measurement; null before the first.
        /// </summary>
        public AnalyticsStorageMeasurement? LastMeasurement
        {
            get { return Volatile.Read(ref _Last); }
        }

        #endregion

        #region Private-Members

        private const string _Header = "[AnalyticsStorageService] ";
        private const double PostgresPageBytes = 8192;

        private static readonly StorageGroupEnum[] _Order = new StorageGroupEnum[]
        {
            StorageGroupEnum.AnalyticsRollups,
            StorageGroupEnum.SetupRollups,
            StorageGroupEnum.Counters,
            StorageGroupEnum.DimensionCounts,
            StorageGroupEnum.Samples,
            StorageGroupEnum.SlowRequests,
            StorageGroupEnum.RequestHistory,
            StorageGroupEnum.TcpSessionHistory,
            StorageGroupEnum.ManagementHistory
        };

        private static readonly string[] _RequestHistoryCompanions = new string[] { "request_history_tags" };

        private readonly IDatabaseDriver _Driver;
        private readonly SwitchboardSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;
        private readonly SemaphoreSlim _MeasureLock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();

        private AnalyticsStorageMeasurement? _Last = null;
        private Task? _Loop = null;
        private Task? _Refresh = null;
        private int _Stopped = 0;
        private int _Stale = 0;
        private bool _Logged = false;
        private long _Generation = 0;
        private long _ChunkRows = 50000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Nothing runs until <see cref="Start"/> or a request.
        /// </summary>
        /// <param name="driver">Open database driver.</param>
        /// <param name="settings">Live settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="clock">UTC clock; null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when driver or settings is null.</exception>
        public AnalyticsStorageService(IDatabaseDriver driver, SwitchboardSettings settings, LoggingModule? logging, Func<DateTime>? clock = null)
        {
            _Driver = driver ?? throw new ArgumentNullException(nameof(driver));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// True once the background measurement has been started (<see cref="Start"/>). The daemon starts it only while analytics or a history (request, TCP session, or management) is on (7.1.0).
        /// </summary>
        public bool IsRunning => Volatile.Read(ref _Loop) != null;

        /// <summary>
        /// Start the background loop: a first measurement after <see cref="StartDelay"/>, logged once, then one each
        /// interval. Calling it again does nothing.
        /// </summary>
        public void Start()
        {
            if (_Loop != null) return;
            _Loop = Task.Run(() => LoopAsync(_Cts.Token));
        }

        /// <summary>
        /// The response for <c>GET /analytics/storage</c>: the last measurement with the live settings. Waits for a
        /// measurement only when there is none yet; a stale one starts a new measurement in the background.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<AnalyticsStorageResponse> GetAsync(CancellationToken token = default)
        {
            AnalyticsStorageMeasurement? last = Volatile.Read(ref _Last);
            if (last == null)
            {
                last = await MeasureAsync(token).ConfigureAwait(false);
            }
            else if (IsStale(last))
            {
                RefreshInBackground();
            }
            return AnalyticsStorageProjection.Build(last, _Settings, ActiveSeries?.Invoke() ?? 0);
        }

        /// <summary>
        /// Mark the last measurement stale (after the analytics tables were cleared), so the next request starts a new
        /// one in the background.
        /// </summary>
        public void Invalidate()
        {
            Interlocked.Exchange(ref _Stale, 1);
        }

        /// <summary>
        /// Measure now (one measurement at a time; a caller that waited for another's measurement gets it) and keep
        /// the result.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The measurement.</returns>
        public async Task<AnalyticsStorageMeasurement> MeasureAsync(CancellationToken token = default)
        {
            long generation = Interlocked.Read(ref _Generation);
            await _MeasureLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                AnalyticsStorageMeasurement? last = Volatile.Read(ref _Last);
                if (last != null && Interlocked.Read(ref _Generation) != generation && Volatile.Read(ref _Stale) == 0) return last;

                long started = Stopwatch.GetTimestamp();
                AnalyticsStorageMeasurement measurement = await MeasureCoreAsync(token).ConfigureAwait(false);
                measurement.MeasureMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                Interlocked.Exchange(ref _Stale, 0);
                Volatile.Write(ref _Last, measurement);
                Interlocked.Increment(ref _Generation);
                return measurement;
            }
            finally
            {
                _MeasureLock.Release();
            }
        }

        /// <summary>
        /// The startup log line for a response: the database size, free disk, and current rows per history. The
        /// forecast fields stay in the API response but are not logged (they extrapolate from a short window). Holds
        /// no file paths or secrets.
        /// </summary>
        /// <param name="response">Response.</param>
        /// <returns>Text.</returns>
        public static string Describe(AnalyticsStorageResponse response)
        {
            ArgumentNullException.ThrowIfNull(response);
            string text = "storage: database " + FormatBytes(response.DatabaseBytes) + " on " + (response.DatabaseType == "Postgres" ? "PostgreSQL" : "SQLite");
            if (response.FreeDiskBytes.HasValue) text += " (" + FormatBytes(response.FreeDiskBytes.Value) + " free on its volume)";
            text += "; rows: request history " + Rows(response, StorageGroupEnum.RequestHistory)
                + ", TCP session history " + Rows(response, StorageGroupEnum.TcpSessionHistory)
                + ", management history " + Rows(response, StorageGroupEnum.ManagementHistory);
            if (response.Unbounded) text += "; a history keeps rows until deleted, so it grows without a limit";
            if (response.Warnings.Contains(StorageWarningEnum.LowFreeDisk)) text += "; the free disk is low";
            return text;
        }

        /// <summary>
        /// Format a byte count with a binary unit, for log lines.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Text such as <c>12.3 MB</c>.</returns>
        public static string FormatBytes(long bytes)
        {
            string[] units = new string[] { "B", "KB", "MB", "GB", "TB" };
            double value = Math.Max(0, bytes);
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return unit == 0
                ? value.ToString("0", CultureInfo.InvariantCulture) + " " + units[unit]
                : value.ToString("0.0", CultureInfo.InvariantCulture) + " " + units[unit];
        }

        /// <summary>
        /// Stop the loop.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task StopAsync()
        {
            if (Interlocked.Exchange(ref _Stopped, 1) == 1) return;
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            Task? loop = _Loop;
            if (loop != null)
            {
                try { await loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            Task? refresh = _Refresh;
            if (refresh != null)
            {
                try { await refresh.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }

        /// <summary>
        /// Stop the loop and release resources.
        /// </summary>
        public void Dispose()
        {
            try
            {
                StopAsync().Wait(TimeSpan.FromSeconds(10));
            }
            catch (AggregateException)
            {
            }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private bool IsStale(AnalyticsStorageMeasurement last)
        {
            if (Volatile.Read(ref _Stale) == 1) return true;
            return _Clock() - last.MeasuredUtc >= Interval(last);
        }

        private static TimeSpan Interval(AnalyticsStorageMeasurement last)
        {
            TimeSpan scaled = TimeSpan.FromMilliseconds(Math.Min((double)last.MeasureMs * 60, TimeSpan.FromHours(1).TotalMilliseconds));
            return scaled > MinimumInterval ? scaled : MinimumInterval;
        }

        private void RefreshInBackground()
        {
            if (Volatile.Read(ref _Stopped) == 1) return;
            Task? running = _Refresh;
            if (running != null && !running.IsCompleted) return;
            CancellationToken token = _Cts.Token;
            _Refresh = Task.Run(async () =>
            {
                try
                {
                    await MeasureAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception e)
                {
                    _Logging?.Warn(_Header + "storage measurement failed: " + e.GetType().Name + ": " + e.Message);
                }
            });
        }

        private async Task LoopAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(StartDelay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (!token.IsCancellationRequested)
            {
                try
                {
                    AnalyticsStorageMeasurement? last = Volatile.Read(ref _Last);
                    bool due = last == null || IsStale(last);
                    bool mine = last == null || (MeasureInBackground?.Invoke() ?? true);
                    if (due && mine) last = await MeasureAsync(token).ConfigureAwait(false);
                    if (!_Logged && last != null)
                    {
                        // Once after start, from the first measurement (a request may have taken it first).
                        _Logged = true;
                        _Logging?.Info(_Header + Describe(AnalyticsStorageProjection.Build(last, _Settings, ActiveSeries?.Invoke() ?? 0)));
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    _Logging?.Warn(_Header + "storage measurement failed: " + e.GetType().Name + ": " + e.Message);
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private async Task<AnalyticsStorageMeasurement> MeasureCoreAsync(CancellationToken token)
        {
            DateTime now = _Clock();
            StorageDatabaseInfo db = await _Driver.ReadStorageDatabaseAsync(token).ConfigureAwait(false);
            bool sqlite = _Driver.DatabaseType == DatabaseTypeEnum.Sqlite;
            AnalyticsStorageMeasurement m = new AnalyticsStorageMeasurement
            {
                MeasuredUtc = now,
                DatabaseType = sqlite ? "Sqlite" : "Postgres",
                DatabaseBytes = db.DatabaseBytes,
                UnusedBytes = db.UnusedBytes,
                Estimated = sqlite
            };
            ReadDisk(db.FilePath, m);

            Dictionary<string, StorageTableInfo> tables = new Dictionary<string, StorageTableInfo>(StringComparer.Ordinal);
            foreach (StorageTableInfo t in db.Tables)
            {
                if (StorageRowQuery.IsIdentifier(t.Name)) tables[t.Name] = t;
            }

            // Rows, rates, and a sampled size per row (relative weights) for each table; bytes follow below.
            Dictionary<string, double> weighted = new Dictionary<string, double>(StringComparer.Ordinal);
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
            foreach (StorageGroupEnum group in _Order)
            {
                string table = Table(group);
                known.Add(table);
                AnalyticsStorageGroupMeasurement g = new AnalyticsStorageGroupMeasurement { Group = group };
                g.Tables.Add(table);
                foreach (string companion in CompanionTables(group))
                {
                    known.Add(companion);
                    if (tables.ContainsKey(companion)) g.Tables.Add(companion);
                }
                m.Groups.Add(g);
                if (!tables.ContainsKey(table)) continue;
                try
                {
                    if (AnalyticsStorageProjection.IsBucketed(group))
                        weighted[table] = await MeasureBucketedAsync(g, table, now, token).ConfigureAwait(false);
                    else
                        weighted[table] = await MeasureHistoryAsync(g, table, TimeColumn(group), now, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    _Logging?.Debug(_Header + "table " + table + " not measured: " + e.GetType().Name + ": " + e.Message);
                }
            }

            AnalyticsStorageGroupMeasurement other = new AnalyticsStorageGroupMeasurement { Group = StorageGroupEnum.Other };
            m.Groups.Add(other);
            Dictionary<string, long> otherRows = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (StorageTableInfo t in tables.Values.OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                if (known.Contains(t.Name)) continue;
                other.Tables.Add(t.Name);
                try
                {
                    StorageRowQuery q = new StorageRowQuery(t.Name, null, null);
                    long rows = await _Driver.CountStorageRowsAsync(q, token).ConfigureAwait(false);
                    otherRows[t.Name] = rows;
                    other.Rows += rows;
                    if (sqlite && rows > 0)
                    {
                        double sample = await _Driver.SampleStorageRowBytesAsync(q, token).ConfigureAwait(false) ?? AnalyticsStorageProjection.FallbackBytesPerRow(StorageGroupEnum.Other, 1);
                        weighted[t.Name] = rows * sample;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    _Logging?.Debug(_Header + "table " + t.Name + " not measured: " + e.GetType().Name + ": " + e.Message);
                }
            }

            // Bytes per table: measured on PostgreSQL; on SQLite the used pages split by weight (rows times sampled row
            // size, plus a page for the table and each index).
            Dictionary<string, double> scale = new Dictionary<string, double>(StringComparer.Ordinal);
            Dictionary<string, long> bytes = new Dictionary<string, long>(StringComparer.Ordinal);
            if (sqlite)
            {
                long pageSize = db.PageSize ?? 4096;
                double used = Math.Max(0, db.DatabaseBytes - (db.UnusedBytes ?? 0));
                double total = 0;
                Dictionary<string, double> raw = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (StorageTableInfo t in tables.Values)
                {
                    weighted.TryGetValue(t.Name, out double w);
                    double r = (1 + t.IndexCount) * (double)pageSize + w;
                    raw[t.Name] = r;
                    total += r;
                }
                double factor = total > 0 ? used / total : 0;
                foreach (KeyValuePair<string, double> kvp in raw)
                {
                    bytes[kvp.Key] = (long)Math.Round(kvp.Value * factor);
                    scale[kvp.Key] = factor;
                }
            }
            else
            {
                foreach (StorageTableInfo t in tables.Values)
                {
                    long b = t.Bytes ?? 0;
                    bytes[t.Name] = b;
                    weighted.TryGetValue(t.Name, out double w);

                    // A relation's first pages (heap, and about two per index) hold no rows' worth of data yet, so
                    // they are left out of what one more row costs; a small table then scales by 1 to 10.
                    double fixedBytes = (1 + 2.0 * t.IndexCount) * PostgresPageBytes;
                    scale[t.Name] = w > 0 ? Math.Clamp((b - fixedBytes) / w, 1, 10) : 0;
                }
            }

            foreach (AnalyticsStorageGroupMeasurement g in m.Groups)
            {
                if (g.Group == StorageGroupEnum.Other)
                {
                    foreach (string t in g.Tables)
                    {
                        bytes.TryGetValue(t, out long b);
                        g.Bytes += b;
                    }
                    g.BytesPerRow = g.Rows > 0 ? (double)g.Bytes / g.Rows : AnalyticsStorageProjection.FallbackBytesPerRow(g.Group, 1);
                    continue;
                }
                string table = g.Tables[0];
                bytes.TryGetValue(table, out long tableBytes);
                scale.TryGetValue(table, out double s);
                g.Bytes = tableBytes;

                // Child tables deleted with the group's rows (request_history_tags) count toward its bytes.
                for (int i = 1; i < g.Tables.Count; i++)
                {
                    bytes.TryGetValue(g.Tables[i], out long companionBytes);
                    g.Bytes += companionBytes;
                }
                if (g.Tiers.Count > 0)
                {
                    foreach (AnalyticsStorageTierMeasurement tm in g.Tiers)
                    {
                        // BytesPerRow holds the sampled size until here.
                        tm.BytesPerRow = s > 0 && tm.BytesPerRow > 0 ? tm.BytesPerRow * s : AnalyticsStorageProjection.FallbackBytesPerRow(g.Group, tm.BucketMinutes);
                        tm.Bytes = (long)Math.Round(tm.Rows * tm.BytesPerRow);
                    }
                }
                // What one more row costs: the sampled row size scaled to the measured bytes (BytesPerRow holds the
                // sample until here), so a table's first pages do not inflate it.
                if (g.Tiers.Count > 0)
                {
                    long rows = g.Tiers.Sum(t => t.Rows);
                    g.BytesPerRow = rows > 0 ? g.Tiers.Sum(t => t.Rows * t.BytesPerRow) / rows : AnalyticsStorageProjection.FallbackBytesPerRow(g.Group, 1);
                }
                else
                {
                    g.BytesPerRow = s > 0 && g.BytesPerRow > 0 && g.Rows > 0 ? g.BytesPerRow * s : AnalyticsStorageProjection.FallbackBytesPerRow(g.Group, 1);
                }
            }
            return m;
        }

        // Returns the table's weight: rows times sampled bytes per row, summed over tiers.
        private async Task<double> MeasureBucketedAsync(AnalyticsStorageGroupMeasurement g, string table, DateTime now, CancellationToken token)
        {
            double weight = 0;
            foreach (int tier in AnalyticsTiers.Minutes)
            {
                AnalyticsStorageTierMeasurement tm = new AnalyticsStorageTierMeasurement { BucketMinutes = tier };
                g.Tiers.Add(tm);
                StorageRowQuery q = new StorageRowQuery(table, "bucket_start_utc", tier);
                DateTime? oldest = await _Driver.ReadStorageOldestAsync(q, token).ConfigureAwait(false);
                if (oldest == null) continue;

                // The recent buckets that can hold data, the open one included.
                DateTime open = AnalyticsTiers.Floor(now, tier);
                DateTime recentFrom = open.AddMinutes(-(double)tier * (RecentBuckets(tier) - 1));
                DateTime first = AnalyticsTiers.Floor(oldest.Value, tier);
                if (first > recentFrom) recentFrom = first;
                double buckets = Math.Max(1, (open - recentFrom).TotalMinutes / tier + 1);
                long recent = await _Driver.CountStorageRowsAsync(q.Window(recentFrom, null), token).ConfigureAwait(false);
                tm.RowsPerBucket = recent / buckets;
                if (g.Group == StorageGroupEnum.DimensionCounts && recent > 0)
                {
                    long clients = await _Driver.CountStorageRowsAsync(q.Window(recentFrom, null).WithFilter(StorageRowFilterEnum.ClientDimensions), token).ConfigureAwait(false);
                    tm.ClientShare = (double)clients / recent;
                }

                tm.Rows = await CountAllAsync(q, oldest.Value, now, tm.RowsPerBucket / tier, token).ConfigureAwait(false);
                g.Rows += tm.Rows;
                if (tm.Rows > 0)
                {
                    double? sample = await _Driver.SampleStorageRowBytesAsync(q, token).ConfigureAwait(false);
                    tm.BytesPerRow = sample ?? AnalyticsStorageProjection.FallbackBytesPerRow(g.Group, tier);
                    weight += tm.Rows * tm.BytesPerRow;
                }
            }
            return weight;
        }

        // Returns the table's weight: rows times sampled bytes per row.
        private async Task<double> MeasureHistoryAsync(AnalyticsStorageGroupMeasurement g, string table, string timeColumn, DateTime now, CancellationToken token)
        {
            StorageRowQuery q = new StorageRowQuery(table, timeColumn, null);
            DateTime? oldest = await _Driver.ReadStorageOldestAsync(q, token).ConfigureAwait(false);
            if (oldest == null) return 0;

            DateTime dayFrom = now.AddDays(-1);
            DateTime from = oldest.Value > dayFrom ? oldest.Value : dayFrom;
            double spanMinutes = Math.Max(60, (now - from).TotalMinutes);
            long recent = await _Driver.CountStorageRowsAsync(q.Window(dayFrom, null), token).ConfigureAwait(false);
            g.RowsPerDay = recent * (1440.0 / spanMinutes);
            if (g.Group == StorageGroupEnum.RequestHistory && recent > 0)
            {
                long errors = await _Driver.CountStorageRowsAsync(q.Window(dayFrom, null).WithFilter(StorageRowFilterEnum.HistoryErrors), token).ConfigureAwait(false);
                g.ErrorShare = (double)errors / recent;
            }

            g.Rows = await CountAllAsync(q, oldest.Value, now, recent / spanMinutes, token).ConfigureAwait(false);
            if (g.Rows <= 0) return 0;
            double? sample = await _Driver.SampleStorageRowBytesAsync(q, token).ConfigureAwait(false);
            g.BytesPerRow = sample ?? AnalyticsStorageProjection.FallbackBytesPerRow(g.Group, 1);
            return g.Rows * g.BytesPerRow;
        }

        // Every row of the query, counted backwards from now in windows of about ChunkRows rows each, so no single
        // statement scans a large table.
        private async Task<long> CountAllAsync(StorageRowQuery q, DateTime oldest, DateTime now, double rowsPerMinute, CancellationToken token)
        {
            double maxMinutes = TimeSpan.FromDays(3650).TotalMinutes;
            long chunk = ChunkRows;
            double window = Math.Clamp(chunk / Math.Max(rowsPerMinute, 0.0001), 1, maxMinutes);
            DateTime? upper = null;
            DateTime cursor = now;
            long total = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                DateTime? from = (cursor - oldest).TotalMinutes <= window ? (DateTime?)null : cursor.AddMinutes(-window);
                long n = await _Driver.CountStorageRowsAsync(q.Window(from, upper), token).ConfigureAwait(false);
                total += n;
                if (from == null) return total;
                upper = from;
                cursor = from.Value;
                if (n > chunk * 2) window = Math.Max(1, window / 2);
                else if (n < chunk / 2) window = Math.Min(maxMinutes, window * 2);
            }
        }

        private static int RecentBuckets(int tier)
        {
            switch (tier)
            {
                case 1: return 15;
                case 15: return 4;
                case 60: return 6;
                default: return 2;
            }
        }

        private static string Table(StorageGroupEnum group)
        {
            switch (group)
            {
                case StorageGroupEnum.AnalyticsRollups: return "analytics_rollups";
                case StorageGroupEnum.SetupRollups: return "analytics_setup_rollups";
                case StorageGroupEnum.Counters: return "analytics_counters";
                case StorageGroupEnum.DimensionCounts: return "analytics_dimension_counts";
                case StorageGroupEnum.Samples: return "analytics_samples";
                case StorageGroupEnum.SlowRequests: return "analytics_slow_requests";
                case StorageGroupEnum.RequestHistory: return "request_history";
                case StorageGroupEnum.TcpSessionHistory: return "tcp_session_history";
                case StorageGroupEnum.ManagementHistory: return "management_history";
                default: throw new ArgumentOutOfRangeException(nameof(group));
            }
        }

        // Child tables whose rows are deleted with the group's rows (foreign key cascade), measured with the group.
        private static string[] CompanionTables(StorageGroupEnum group)
        {
            return group == StorageGroupEnum.RequestHistory ? _RequestHistoryCompanions : Array.Empty<string>();
        }

        private static string TimeColumn(StorageGroupEnum group)
        {
            switch (group)
            {
                case StorageGroupEnum.SlowRequests: return "created_utc";
                case StorageGroupEnum.TcpSessionHistory: return "closed_utc";
                default: return "timestamp_utc";
            }
        }

        private static string Rows(AnalyticsStorageResponse response, StorageGroupEnum group)
        {
            AnalyticsStorageGroup? g = response.Groups.FirstOrDefault(x => x.Group == group);
            return (g?.Rows ?? 0).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        }

        private void ReadDisk(string? filePath, AnalyticsStorageMeasurement m)
        {
            if (String.IsNullOrEmpty(filePath)) return;
            try
            {
                string full = Path.GetFullPath(filePath);
                string? root = Path.GetPathRoot(full);
                if (String.IsNullOrEmpty(root)) return;

                // The drive whose mount point is the longest prefix of the file's path holds it.
                DriveInfo? best = null;
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    string name = d.Name;
                    if (!full.StartsWith(name, StringComparison.Ordinal)) continue;
                    if (best == null || name.Length > best.Name.Length) best = d;
                }
                if (best == null || !best.IsReady) return;
                m.FreeDiskBytes = best.AvailableFreeSpace;
                m.DiskBytes = best.TotalSize;

                // On Linux, .NET scales block counts by f_bsize, which is not the block unit when it differs from
                // f_frsize (Docker Desktop's file sharing reports a 1 MiB f_bsize with 4 KiB blocks, so free space
                // came out 256 times too large). statvfs with f_frsize is the correct reading.
                string? directory = Path.GetDirectoryName(full);
                if (OperatingSystem.IsLinux() && !String.IsNullOrEmpty(directory)
                    && LinuxStatvfs.TryRead(directory, out long free, out long total))
                {
                    m.FreeDiskBytes = free;
                    m.DiskBytes = total;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException || e is System.Security.SecurityException)
            {
                _Logging?.Debug(_Header + "free disk not read: " + e.GetType().Name);
            }
        }

        #endregion
    }
}
