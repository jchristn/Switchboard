#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Drains the recorder into the four tiers and writes them (ANALYTICS.md, Tiers, retention, and resolution).
    /// <list type="bullet">
    /// <item>A flush runs every <c>Analytics.FlushIntervalSeconds</c> and at every minute boundary, so a drain never
    /// spans two minutes; what it drained is attributed to the minute containing the middle of the drained interval.</item>
    /// <item>Each flush adds the drained minute to this instance's open bucket of all four tiers and writes those
    /// buckets whole, with the instance's last flush, in one transaction. A minute and the hour containing it never
    /// disagree.</item>
    /// <item>The first write to a bucket this instance has not written since start reads its own stored rows of that
    /// bucket back first, so a restart in the middle of a bucket neither drops nor double counts.</item>
    /// <item>A failed write keeps what was drained and retries it with the next flush.</item>
    /// <item>A janitor deletes each tier's buckets past its retention, every ten minutes.</item>
    /// </list>
    /// </summary>
    public sealed class AnalyticsFlushService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// This instance's identifier in the analytics tables.
        /// </summary>
        public string InstanceId { get; }

        /// <summary>
        /// The recorder drained by this service.
        /// </summary>
        public AnalyticsRecorder Recorder { get; }

        /// <summary>
        /// Time of the last successful flush, UTC, or null.
        /// </summary>
        public DateTime? LastFlushUtc
        {
            get
            {
                lock (_PendingLock)
                {
                    return _LastFlushUtc;
                }
            }
        }

        /// <summary>
        /// Successful flushes since start.
        /// </summary>
        public long Flushes
        {
            get { return Interlocked.Read(ref _Flushes); }
        }

        /// <summary>
        /// Failed flushes since start.
        /// </summary>
        public long FlushFailures
        {
            get { return Interlocked.Read(ref _FlushFailures); }
        }

        /// <summary>
        /// Approximate bytes of the analytics tables and their indexes, measured after the first successful flush and
        /// after each prune; null until measured or when the database cannot report it.
        /// </summary>
        public long? StoredBytes
        {
            get
            {
                long value = Interlocked.Read(ref _StoredBytes);
                return value < 0 ? null : value;
            }
        }

        /// <summary>
        /// Interval between janitor runs.
        /// </summary>
        public static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(10);

        #endregion

        #region Private-Members

        private const string _Header = "[AnalyticsFlushService] ";

        private readonly SwitchboardSettings _Settings;
        private readonly IDatabaseDriver _Driver;
        private readonly string? _Version;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;
        private readonly SemaphoreSlim _FlushLock = new SemaphoreSlim(1, 1);
        private readonly object _PendingLock = new object();
        private readonly SortedDictionary<DateTime, AnalyticsRollupSet> _Pending = new SortedDictionary<DateTime, AnalyticsRollupSet>();
        private readonly Dictionary<int, AnalyticsStoredBucket> _Open = new Dictionary<int, AnalyticsStoredBucket>();
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly List<SlowRequest> _PendingSlow = new List<SlowRequest>();

        private DateTime? _LastDrainUtc = null;
        private DateTime? _LastFlushUtc = null;
        private long _Flushes = 0;
        private long _FlushFailures = 0;
        private Task? _Loop = null;
        private int _Stopped = 0;
        private long _StoredBytes = -1;
        private int _StoredBytesMeasured = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Nothing runs until <see cref="Start"/>; <see cref="FlushAsync"/> and <see cref="PruneAsync"/>
        /// can also be called directly.
        /// </summary>
        /// <param name="settings">Settings, read live (the <c>Analytics</c> block).</param>
        /// <param name="recorder">Recorder to drain.</param>
        /// <param name="driver">Open database driver.</param>
        /// <param name="instanceId">This instance's identifier.</param>
        /// <param name="version">Switchboard version recorded with each flush; may be null.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="clock">UTC clock; null for <see cref="DateTime.UtcNow"/>. Tests pass a manual clock.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings, recorder, driver, or instanceId is null.</exception>
        public AnalyticsFlushService(
            SwitchboardSettings settings,
            AnalyticsRecorder recorder,
            IDatabaseDriver driver,
            string instanceId,
            string? version,
            LoggingModule? logging,
            Func<DateTime>? clock = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            Recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
            _Driver = driver ?? throw new ArgumentNullException(nameof(driver));
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            InstanceId = instanceId;
            _Version = version;
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// True once the flush and janitor loop has been started (<see cref="Start"/>). The daemon starts it only while <c>Analytics.Enable</c> is true, or once it is switched on (7.1.0).
        /// </summary>
        public bool IsRunning => Volatile.Read(ref _Loop) != null;

        /// <summary>
        /// Start the flush and janitor loop. Idempotent.
        /// </summary>
        public void Start()
        {
            if (_Loop != null) return;
            _Loop = Task.Run(() => LoopAsync(_Cts.Token));
        }

        /// <summary>
        /// Drain the recorder and write this instance's open buckets of every tier, with each bucket's dimension values
        /// capped (<see cref="AnalyticsRollupSet.CapDimensions"/>); then store the slow requests captured since the last
        /// flush. What fails to write is kept for the next flush.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when every write succeeded.</returns>
        public async Task<bool> FlushAsync(CancellationToken token = default)
        {
            await _FlushLock.WaitAsync(token).ConfigureAwait(false);
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            bool success = false;
            try
            {
                DateTime now = _Clock();
                AnalyticsRollupSet drained = Recorder.Drain();
                DateTime from = _LastDrainUtc ?? now;
                _LastDrainUtc = now;
                DateTime middle = new DateTime(from.Ticks + (now.Ticks - from.Ticks) / 2, DateTimeKind.Utc);
                DateTime minute = AnalyticsTiers.Floor(middle, 1);

                List<KeyValuePair<DateTime, AnalyticsRollupSet>> pending = new List<KeyValuePair<DateTime, AnalyticsRollupSet>>();
                lock (_PendingLock)
                {
                    if (!drained.IsEmpty)
                    {
                        if (_Pending.TryGetValue(minute, out AnalyticsRollupSet? existing)) existing.Merge(drained);
                        else _Pending[minute] = drained;
                    }
                    foreach (KeyValuePair<DateTime, AnalyticsRollupSet> kvp in _Pending) pending.Add(kvp);
                }

                try
                {
                    // The candidate content of every bucket touched: what this instance already wrote plus the minutes.
                    Dictionary<string, AnalyticsStoredBucket> candidates = new Dictionary<string, AnalyticsStoredBucket>(StringComparer.Ordinal);
                    List<AnalyticsStoredBucket> ordered = new List<AnalyticsStoredBucket>();
                    foreach (KeyValuePair<DateTime, AnalyticsRollupSet> kvp in pending)
                    {
                        foreach (int tier in AnalyticsTiers.Minutes)
                        {
                            DateTime start = AnalyticsTiers.Floor(kvp.Key, tier);
                            string key = tier + "|" + start.Ticks;
                            if (!candidates.TryGetValue(key, out AnalyticsStoredBucket? candidate))
                            {
                                AnalyticsRollupSet basis = await ReadBasisAsync(tier, start, token).ConfigureAwait(false);
                                candidate = new AnalyticsStoredBucket(tier, start, InstanceId, basis);
                                candidates[key] = candidate;
                                ordered.Add(candidate);
                            }
                            candidate.Rollups.Merge(kvp.Value);
                        }
                    }
                    foreach (AnalyticsStoredBucket candidate in ordered) candidate.Rollups.CapDimensions();

                    await _Driver.WriteAnalyticsAsync(InstanceId, _Version, _Settings.Analytics.FlushIntervalSeconds, now, ordered, token).ConfigureAwait(false);

                    foreach (AnalyticsStoredBucket bucket in ordered)
                    {
                        if (!_Open.TryGetValue(bucket.BucketMinutes, out AnalyticsStoredBucket? open) || open.BucketStartUtc <= bucket.BucketStartUtc)
                            _Open[bucket.BucketMinutes] = bucket;
                    }

                    lock (_PendingLock)
                    {
                        foreach (KeyValuePair<DateTime, AnalyticsRollupSet> kvp in pending) _Pending.Remove(kvp.Key);
                        _LastFlushUtc = now;
                    }
                    Interlocked.Increment(ref _Flushes);
                    success = await FlushSlowRequestsAsync(token).ConfigureAwait(false);
                    return success;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    Interlocked.Increment(ref _FlushFailures);
                    _Logging?.Warn(_Header + "flush failed, kept for the next flush: " + e.GetType().Name + ": " + e.Message);
                    return false;
                }
            }
            finally
            {
                if (success || !token.IsCancellationRequested)
                    Switchboard.Core.Telemetry.AnalyticsTelemetry.RecordFlush(success, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds);
                _FlushLock.Release();
            }
        }

        /// <summary>
        /// Delete each tier's buckets past its retention, and slow requests past <c>Analytics.SlowRequestRetentionDays</c>,
        /// for every instance.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        public async Task<int> PruneAsync(CancellationToken token = default)
        {
            DateTime now = _Clock();
            AnalyticsSettings settings = _Settings.Analytics;
            int deleted = 0;
            foreach (int tier in AnalyticsTiers.Minutes)
            {
                DateTime cutoff = AnalyticsTiers.Floor(now - AnalyticsTiers.Retention(settings, tier), tier);
                deleted += await _Driver.DeleteAnalyticsOlderThanAsync(tier, cutoff, token).ConfigureAwait(false);
            }
            deleted += await _Driver.DeleteSlowRequestsOlderThanAsync(now.AddDays(-settings.SlowRequestRetentionDays), token).ConfigureAwait(false);
            if (deleted > 0) _Logging?.Debug(_Header + "pruned " + deleted + " analytics rows past retention");
            await MeasureStoredBytesAsync(token).ConfigureAwait(false);
            return deleted;
        }

        /// <summary>
        /// What this instance recorded and has not written yet: minutes kept from a failed flush and the recorder's
        /// undrained records. A query adds it to the open bucket, so a request shows up at once on the instance that
        /// served it.
        /// </summary>
        /// <returns>The unwritten rollups.</returns>
        public AnalyticsRollupSet SnapshotUnflushed()
        {
            AnalyticsRollupSet set = Recorder.Snapshot();
            lock (_PendingLock)
            {
                foreach (AnalyticsRollupSet pending in _Pending.Values) set.Merge(pending);
            }
            return set;
        }

        /// <summary>
        /// Clear analytics (<c>DELETE /analytics?confirm=true</c>): delete every instance's rows (gauge samples and slow
        /// requests included), and discard what this instance recorded and has not written yet (slow requests included),
        /// its open buckets, and minutes kept from a failed flush. Runs under
        /// the flush lock, so no flush writes this instance's old records back afterwards.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        public async Task<int> ResetAsync(CancellationToken token = default)
        {
            await _FlushLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                int deleted = await _Driver.DeleteAllAnalyticsAsync(token).ConfigureAwait(false);
                _Open.Clear();
                Recorder.Drain();
                _PendingSlow.Clear();
                Recorder.SlowRequests.Clear();
                lock (_PendingLock)
                {
                    _Pending.Clear();
                }
                return deleted;
            }
            finally
            {
                _FlushLock.Release();
            }
        }

        /// <summary>
        /// Stop the loop and flush once more, so the open minute is written. Idempotent.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task StopAsync()
        {
            if (Interlocked.Exchange(ref _Stopped, 1) == 1) return;
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            if (_Loop != null)
            {
                try { await _Loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }

            // Never started and analytics off: nothing was recorded, so nothing (not even this instance's row) is written.
            if (_Loop == null && !_Settings.Analytics.Enable) return;
            try
            {
                await FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "final flush failed: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Stop (with a final flush) and release resources.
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

        private async Task<bool> FlushSlowRequestsAsync(CancellationToken token)
        {
            Recorder.DrainSlowRequests(_PendingSlow);
            if (_PendingSlow.Count == 0) return true;
            int capacity = Recorder.SlowRequests.Capacity;
            if (_PendingSlow.Count > capacity) _PendingSlow.RemoveRange(0, _PendingSlow.Count - capacity);
            try
            {
                await _Driver.InsertSlowRequestsAsync(_PendingSlow, token).ConfigureAwait(false);
                _PendingSlow.Clear();
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                Interlocked.Increment(ref _FlushFailures);
                _Logging?.Warn(_Header + "slow request write failed, kept for the next flush: " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        private async Task MeasureStoredBytesAsync(CancellationToken token)
        {
            try
            {
                long? bytes = await _Driver.ReadAnalyticsStoredBytesAsync(token).ConfigureAwait(false);
                Interlocked.Exchange(ref _StoredBytes, bytes ?? -1);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                _Logging?.Debug(_Header + "stored bytes not measured: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private async Task<AnalyticsRollupSet> ReadBasisAsync(int tier, DateTime start, CancellationToken token)
        {
            if (_Open.TryGetValue(tier, out AnalyticsStoredBucket? open) && open.BucketStartUtc == start) return open.Rollups.Clone();

            AnalyticsBucketQuery query = new AnalyticsBucketQuery
            {
                BucketMinutes = tier,
                FromUtc = start,
                ToUtc = start.AddMinutes(tier),
                Instances = new List<string> { InstanceId }
            };
            AnalyticsRollupSet basis = new AnalyticsRollupSet();
            foreach (AnalyticsStoredBucket stored in await _Driver.ReadAnalyticsBucketsAsync(query, token).ConfigureAwait(false))
                basis.Merge(stored.Rollups);
            return basis;
        }

        private async Task LoopAsync(CancellationToken token)
        {
            DateTime nextPrune = DateTime.UtcNow.AddMinutes(1);
            DateTime nextFlush = NextFlush(DateTime.UtcNow);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    Recorder.ApplySettings(_Settings.Analytics);
                    DateTime now = DateTime.UtcNow;
                    if (now >= nextFlush)
                    {
                        bool flushed = await FlushAsync(token).ConfigureAwait(false);
                        nextFlush = NextFlush(DateTime.UtcNow);
                        if (flushed && Interlocked.Exchange(ref _StoredBytesMeasured, 1) == 0) await MeasureStoredBytesAsync(token).ConfigureAwait(false);
                    }
                    if (now >= nextPrune)
                    {
                        nextPrune = now + PruneInterval;
                        await PruneAsync(token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception e)
                {
                    _Logging?.Warn(_Header + "analytics loop error: " + e.GetType().Name + ": " + e.Message);
                }
            }
        }

        private DateTime NextFlush(DateTime now)
        {
            DateTime byInterval = now.AddSeconds(_Settings.Analytics.FlushIntervalSeconds);
            DateTime boundary = AnalyticsTiers.Floor(now, 1).AddMinutes(1);
            return byInterval < boundary ? byInterval : boundary;
        }

        #endregion
    }
}
