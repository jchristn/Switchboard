#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Records management API requests in management history. The management listener hands each finished request to
    /// <see cref="Submit"/>, which checks <see cref="ManagementHistorySettings.Enable"/> and
    /// <see cref="ManagementHistorySettings.ExcludePaths"/> and queues the record; a single background writer masks the
    /// request body (<see cref="ManagementBodyMasker"/>) and stores queued records in batches, so database writes never
    /// run on the request path. When the queue (<see cref="QueueCapacity"/>) is full, records are dropped. A second
    /// task deletes records older than <see cref="ManagementHistorySettings.RetentionDays"/> shortly after startup
    /// (<see cref="HistoryCleanupSchedule"/>), then every <see cref="CleanupIntervalSeconds"/>. Settings are read on each call, so changes apply without a restart.
    /// The writer and the cleanup run only while management history is in use (7.1.0): they start with the service when
    /// <see cref="ManagementHistorySettings.Enable"/> is true, and otherwise with the first record submitted after it is
    /// switched on. Thread-safe.
    /// </summary>
    public class ManagementHistoryCaptureService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Records waiting to be written; further records are dropped while this many wait.
        /// </summary>
        public const int QueueCapacity = 10000;

        /// <summary>
        /// Most records stored in one database transaction.
        /// </summary>
        public const int BatchSize = 100;

        /// <summary>
        /// Longest time in milliseconds the writer waits for more records to fill a batch once it has one.
        /// </summary>
        public const int BatchMaxWaitMs = 50;

        /// <summary>
        /// Seconds between retention prunes.
        /// </summary>
        public const int CleanupIntervalSeconds = 3600;

        /// <summary>
        /// The instance recorded on every record (<see cref="ManagementHistoryRecord.InstanceId"/>).
        /// </summary>
        public string InstanceId
        {
            get => _InstanceId;
        }

        /// <summary>
        /// The management base path, so the default exclusions follow it (<see cref="ManagementHistorySettings.IsExcluded"/>).
        /// </summary>
        public string BasePath
        {
            get => _BasePath;
        }

        /// <summary>
        /// Records written to the database since startup.
        /// </summary>
        public long Written
        {
            get => Interlocked.Read(ref _Written);
        }

        /// <summary>
        /// Requests not recorded because their path matched <see cref="ManagementHistorySettings.ExcludePaths"/>.
        /// </summary>
        public long Excluded
        {
            get => Interlocked.Read(ref _Excluded);
        }

        /// <summary>
        /// Records dropped because the queue was full or the write failed.
        /// </summary>
        public long Dropped
        {
            get => Interlocked.Read(ref _Dropped);
        }

        /// <summary>
        /// Records queued or being written.
        /// </summary>
        public long Pending
        {
            get => Interlocked.Read(ref _Pending);
        }

        /// <summary>
        /// Analytics recorder for the history counters (<c>HistoryWritten</c>, <c>HistoryDisabled</c> for an excluded
        /// path, <c>HistoryDropped</c>) under the listener <see cref="ListenerValidator.ManagementListenerId"/>
        /// (ANALYTICS.md, Counters); null counts nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder? Analytics { get; set; } = null;

        /// <summary>
        /// The settings the service reads. Never null.
        /// </summary>
        public ManagementHistorySettings Settings
        {
            get => _Settings;
        }

        /// <summary>
        /// Fill of the write queue: records queued or being written over the queue capacity, 0 to 1 (can briefly
        /// exceed 1 while a batch is written).
        /// </summary>
        public double QueueFill
        {
            get => (double)Interlocked.Read(ref _Pending) / QueueCapacity;
        }

        /// <summary>
        /// Paces this service's retention cleanup so it yields to the history writers. The default pacer watches this
        /// service's own queue (<see cref="QueueFill"/>); <see cref="SwitchboardDaemon"/> gives the request, TCP
        /// session, and management history services one shared pacer that watches all three queues, since they share
        /// the database, so their cleanups also take turns.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null.</exception>
        public HistoryCleanupPacer CleanupPacer
        {
            get => _CleanupPacer;
            set => _CleanupPacer = value ?? throw new ArgumentNullException(nameof(CleanupPacer));
        }

        /// <summary>
        /// Logging module.
        /// </summary>
        public LoggingModule Logging
        {
            get => _Logging;
            set => _Logging = value ?? throw new ArgumentNullException(nameof(Logging));
        }

        #endregion

        #region Private-Members

        private readonly ManagementHistorySettings _Settings;
        private readonly SwitchboardClient _Client;
        private readonly string _InstanceId;
        private readonly string _BasePath;
        private LoggingModule _Logging;
        private readonly string _Header = "[ManagementHistoryCaptureService] ";
        private readonly CancellationTokenSource _TokenSource;
        private Task? _CleanupTask = null;
        private int _LoopsStarted = 0;
        private readonly Channel<ManagementHistoryRecord> _Queue;
        private HistoryCleanupPacer _CleanupPacer = new HistoryCleanupPacer();
        private Task? _WriterTask = null;
        private long _Written = 0;
        private long _Excluded = 0;
        private long _Dropped = 0;
        private long _Pending = 0;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start the writer and the retention cleanup.
        /// </summary>
        /// <param name="settings">Management history settings, read live.</param>
        /// <param name="client">Switchboard client.</param>
        /// <param name="logging">Logging module.</param>
        /// <param name="instanceId">Instance recorded on every record; null or empty for the machine name.</param>
        /// <param name="basePath">Management base path; null or empty for <see cref="ManagementHistorySettings.DefaultBasePath"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings, client, or logging is null.</exception>
        public ManagementHistoryCaptureService(
            ManagementHistorySettings settings,
            SwitchboardClient client,
            LoggingModule logging,
            string? instanceId = null,
            string? basePath = null)
        {
            _InstanceId = String.IsNullOrWhiteSpace(instanceId) ? Environment.MachineName : instanceId;
            _BasePath = String.IsNullOrWhiteSpace(basePath) ? ManagementHistorySettings.DefaultBasePath : basePath.TrimEnd('/');
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Client = client ?? throw new ArgumentNullException(nameof(client));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));

            _TokenSource = new CancellationTokenSource();
            _CleanupPacer.PressureSource = () => QueueFill;

            // Wait mode is never waited on: Submit uses TryWrite, which fails at once when the queue is full.
            _Queue = Channel.CreateBounded<ManagementHistoryRecord>(new BoundedChannelOptions(QueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });

            if (_Settings.Enable) EnsureStarted();
            else _Logging.Info(_Header + "management history is off; the writer and the cleanup start when it is switched on");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a request to a path would be recorded: management history is enabled and the path is not excluded
        /// (an excluded path is counted in <see cref="Excluded"/>). Lets the caller skip building a record.
        /// </summary>
        /// <param name="path">Request path without the query string.</param>
        /// <returns>True when a record for the path would be queued.</returns>
        public bool Accepts(string? path)
        {
            if (!_Settings.Enable || _Disposed) return false;
            if (!_Settings.IsExcluded(path, _BasePath)) return true;
            Interlocked.Increment(ref _Excluded);
            CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDisabled, 1);
            return false;
        }

        /// <summary>
        /// Queue a finished request's record for the background writer, unless management history is disabled or the
        /// path is excluded. Returns at once and never touches the database. A request body on the record is masked by
        /// the writer before it is stored.
        /// </summary>
        /// <param name="record">The record.</param>
        /// <returns>True when the record was queued.</returns>
        /// <exception cref="ArgumentNullException">Thrown when record is null.</exception>
        public bool Submit(ManagementHistoryRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            if (!_Settings.Enable || _Disposed) return false;

            if (_Settings.IsExcluded(record.RequestPath, _BasePath))
            {
                Interlocked.Increment(ref _Excluded);
                CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDisabled, 1);
                return false;
            }

            if (Volatile.Read(ref _LoopsStarted) == 0) EnsureStarted();
            if (String.IsNullOrEmpty(record.InstanceId)) record.InstanceId = _InstanceId;
            Interlocked.Increment(ref _Pending);
            if (_Queue.Writer.TryWrite(record)) return true;

            Interlocked.Decrement(ref _Pending);
            Interlocked.Increment(ref _Dropped);
            CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, 1);
            return false;
        }

        /// <summary>
        /// True once the background writer and the retention cleanup are running (7.1.0): from construction when
        /// <see cref="ManagementHistorySettings.Enable"/> was true then, otherwise from the first record submitted while it
        /// is true. Stays true until disposal.
        /// </summary>
        public bool IsRunning => Volatile.Read(ref _LoopsStarted) == 1;

        /// <summary>
        /// Start the writer and the retention cleanup once; later calls do nothing.
        /// </summary>
        internal void EnsureStarted()
        {
            if (_Disposed) return;
            if (Interlocked.Exchange(ref _LoopsStarted, 1) == 1) return;
            _Logging.Info(_Header + "starting; retention " + _Settings.RetentionDays + " days");
            _CleanupTask = Task.Run(() => CleanupLoopAsync(HistoryCleanupSchedule.FirstDelay(TimeSpan.FromSeconds(CleanupIntervalSeconds)), _TokenSource.Token));
            _WriterTask = Task.Run(() => WriterLoopAsync(_TokenSource.Token));
        }

        /// <summary>
        /// Wait until every queued record has been written (or dropped), or until the timeout passes.
        /// </summary>
        /// <param name="timeout">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the queue is empty; false on timeout.</returns>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        public async Task<bool> FlushAsync(TimeSpan timeout, CancellationToken token = default)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (Interlocked.Read(ref _Pending) > 0)
            {
                if (DateTime.UtcNow >= deadline) return false;
                await Task.Delay(20, token).ConfigureAwait(false);
            }

            return true;
        }

        /// <summary>
        /// Run the retention cleanup now: delete records older than <see cref="ManagementHistorySettings.RetentionDays"/>
        /// (nothing when it is 0).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        public async Task<int> RunCleanupAsync(CancellationToken token = default)
        {
            int days = _Settings.RetentionDays;
            if (days <= 0) return 0;

            try
            {
                CleanupProgress progress = new CleanupProgress(_CleanupPacer);
                int deleted = await _Client.ManagementHistory.DeleteOlderThanAsync(DateTime.UtcNow.AddDays(-days), _CleanupPacer, token).ConfigureAwait(false);
                if (deleted > 0) _Logging.Info(_Header + "deleted " + deleted + " records older than " + days + " days" + progress.Describe());
                return deleted;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging.Warn(_Header + "cleanup failed: " + ex.Message);
                return 0;
            }
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private-Methods

        private void PrepareForStorage(ManagementHistoryRecord record)
        {
            // Only masked JSON is ever stored; anything else (or a body over the limit) is dropped.
            if (record.RequestBody == null) return;
            if (record.RequestBody.Length > _Settings.MaxRequestBodySize)
            {
                record.RequestBody = null;
                return;
            }
            record.RequestBody = ManagementBodyMasker.MaskJson(record.RequestBody);
        }

        private async Task WriteBatchAsync(List<ManagementHistoryRecord> batch, CancellationToken token)
        {
            foreach (ManagementHistoryRecord record in batch)
            {
                try
                {
                    PrepareForStorage(record);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "could not mask a request body, storing the record without it: " + ex.Message);
                    record.RequestBody = null;
                }
            }

            try
            {
                await _Client.ManagementHistory.CreateManyAsync(batch, token).ConfigureAwait(false);
                Interlocked.Add(ref _Written, batch.Count);
                CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryWritten, batch.Count);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && batch.Count > 1)
            {
                // Nothing of the batch was stored. Store the records one at a time so one bad record does not cost the rest.
                _Logging.Warn(_Header + "failed to store a batch of " + batch.Count + " records, storing them one at a time: " + ex.Message);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "failed to store " + batch.Count + " record(s): " + ex.Message);
                Interlocked.Add(ref _Dropped, batch.Count);
                CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, batch.Count);
                return;
            }

            foreach (ManagementHistoryRecord record in batch)
            {
                try
                {
                    await _Client.ManagementHistory.CreateManyAsync(new List<ManagementHistoryRecord> { record }, token).ConfigureAwait(false);
                    Interlocked.Increment(ref _Written);
                    CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryWritten, 1);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "failed to store a record: " + ex.Message);
                    Interlocked.Increment(ref _Dropped);
                    CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, 1);
                }
            }
        }

        private void CountHistory(string name, long count)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder == null || !recorder.Enabled) return;
            recorder.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(name, ListenerValidator.ManagementListenerId, null, null, null), count);
        }

        private async Task WriterLoopAsync(CancellationToken token)
        {
            ChannelReader<ManagementHistoryRecord> reader = _Queue.Reader;
            List<ManagementHistoryRecord> batch = new List<ManagementHistoryRecord>(BatchSize);
            try
            {
                while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    batch.Clear();
                    while (batch.Count < BatchSize && reader.TryRead(out ManagementHistoryRecord? record)) batch.Add(record);
                    if (batch.Count == 0) continue;

                    try
                    {
                        // Wait up to BatchMaxWaitMs for the batch to fill.
                        if (batch.Count < BatchSize)
                        {
                            using (CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token))
                            {
                                wait.CancelAfter(BatchMaxWaitMs);
                                try
                                {
                                    while (batch.Count < BatchSize && await reader.WaitToReadAsync(wait.Token).ConfigureAwait(false))
                                    {
                                        while (batch.Count < BatchSize && reader.TryRead(out ManagementHistoryRecord? record)) batch.Add(record);
                                    }
                                }
                                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                                {
                                    // The wait is over; write what there is.
                                }
                            }
                        }

                        await WriteBatchAsync(batch, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Add(ref _Pending, -batch.Count);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Disposed.
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "writer stopped: " + ex.Message);
            }
        }

        private async Task CleanupLoopAsync(TimeSpan firstDelay, CancellationToken token)
        {
            TimeSpan delay = firstDelay;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    delay = TimeSpan.FromSeconds(CleanupIntervalSeconds);
                    await RunCleanupAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "cleanup loop error: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Dispose pattern.
        /// </summary>
        /// <param name="disposing">True if disposing managed resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_Disposed)
            {
                if (disposing)
                {
                    // Let the writer store what is already queued, for a few seconds at most, then stop everything.
                    _Queue.Writer.TryComplete();
                    try
                    {
                        _WriterTask?.Wait(TimeSpan.FromSeconds(5));
                    }
                    catch
                    {
                        // Ignore errors on dispose
                    }
                    _TokenSource.Cancel();
                    try
                    {
                        _CleanupTask?.Wait(TimeSpan.FromSeconds(5));
                    }
                    catch
                    {
                        // Ignore errors on dispose
                    }
                    _TokenSource.Dispose();
                }

                _Disposed = true;
            }
        }

        #endregion
    }
}
