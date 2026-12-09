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
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Service for capturing TCP session history (v7, F11), as <see cref="RequestHistoryCaptureService"/> does for
    /// requests. The TCP proxy hands each closed connection to <see cref="Submit"/> with the decision of its TCP history
    /// policy; kept records are queued, and a single background writer stores them in batches, so database writes never
    /// run on the relay path. When the queue is full, records are dropped. The batch sizes, the queue capacity, and the
    /// cleanup interval are those of <see cref="SwitchboardSettings.RequestHistory"/> (read at startup);
    /// <see cref="TcpSessionHistorySettings.Enable"/> and <see cref="TcpSessionHistorySettings.RetentionDays"/> are read
    /// live. The writer and the retention cleanup run only while TCP session history is in use: they start with the
    /// service when <see cref="TcpSessionHistorySettings.Enable"/> is true, and otherwise with the first record submitted
    /// after it is switched on (7.1.0), so a daemon with TCP session history off runs no loop for it. Thread-safe.
    /// </summary>
    public class TcpSessionCaptureService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The instance id stamped on every record (<see cref="TcpSessionRecord.InstanceId"/>).
        /// </summary>
        public string InstanceId { get; }

        /// <summary>
        /// Records written to the database since startup.
        /// </summary>
        public long Written
        {
            get => Interlocked.Read(ref _Written);
        }

        /// <summary>
        /// Records not written because the connection fell outside its TCP history policy's sample.
        /// </summary>
        public long SampledOut
        {
            get => Interlocked.Read(ref _SampledOut);
        }

        /// <summary>
        /// Records not written because the TCP history policy, or TCP session history, is disabled.
        /// </summary>
        public long Disabled
        {
            get => Interlocked.Read(ref _Disabled);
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
        /// Fill of the write queue: records queued or being written over the queue capacity, 0 to 1 (can briefly
        /// exceed 1 while a batch is written).
        /// </summary>
        public double QueueFill
        {
            get => _QueueCapacity < 1 ? 0 : (double)Interlocked.Read(ref _Pending) / _QueueCapacity;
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
        /// True when TCP session history is enabled now (<see cref="TcpSessionHistorySettings.Enable"/>).
        /// </summary>
        public bool Enabled => !_Disposed && (_Settings.TcpSessionHistory?.Enable ?? false);

        /// <summary>
        /// True once the background writer and the retention cleanup are running (7.1.0): from construction when
        /// <see cref="TcpSessionHistorySettings.Enable"/> was true then, otherwise from the first record submitted while it
        /// is true. Stays true until disposal.
        /// </summary>
        public bool IsRunning => Volatile.Read(ref _LoopsStarted) == 1;

        /// <summary>
        /// Analytics recorder for the history counters (<c>HistoryWritten</c>, <c>HistorySampledOut</c>,
        /// <c>HistoryDisabled</c>, <c>HistoryDropped</c>) by listener and TCP endpoint (ANALYTICS.md, Counters); null
        /// counts nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder? Analytics { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly SwitchboardSettings _Settings;
        private readonly SwitchboardClient _Client;
        private readonly LoggingModule _Logging;
        private readonly string _Header = "[TcpSessionCaptureService] ";
        private readonly CancellationTokenSource _TokenSource;
        private Task? _CleanupTask = null;
        private readonly Channel<TcpSessionRecord> _Queue;
        private Task? _WriterTask = null;
        private int _LoopsStarted = 0;
        private readonly int _BatchSize;
        private readonly int _BatchMaxWaitMs;
        private readonly int _CleanupIntervalSeconds;
        private readonly int _QueueCapacity;
        private HistoryCleanupPacer _CleanupPacer = new HistoryCleanupPacer();
        private long _Written = 0;
        private long _SampledOut = 0;
        private long _Disabled = 0;
        private long _Dropped = 0;
        private long _Pending = 0;
        private volatile bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start the writer and the retention cleanup.
        /// </summary>
        /// <param name="settings">Settings; <see cref="SwitchboardSettings.TcpSessionHistory"/> is read live. Cannot be
        /// null.</param>
        /// <param name="client">Switchboard client. Cannot be null.</param>
        /// <param name="logging">Logging module. Cannot be null.</param>
        /// <param name="instanceId">Instance id stamped on every record; null or empty uses the machine name.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings, client, or logging is null.</exception>
        public TcpSessionCaptureService(SwitchboardSettings settings, SwitchboardClient client, LoggingModule logging, string? instanceId)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Client = client ?? throw new ArgumentNullException(nameof(client));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            InstanceId = String.IsNullOrEmpty(instanceId) ? Environment.MachineName : instanceId;

            RequestHistorySettings batching = settings.RequestHistory ?? new RequestHistorySettings();
            _BatchSize = batching.BatchSize;
            _BatchMaxWaitMs = batching.BatchMaxWaitMs;
            _CleanupIntervalSeconds = batching.CleanupIntervalSeconds;
            _QueueCapacity = batching.QueueCapacity;
            _CleanupPacer.PressureSource = () => QueueFill;

            _TokenSource = new CancellationTokenSource();

            // Wait mode is never waited on: Submit uses TryWrite, which fails at once when the queue is full.
            _Queue = Channel.CreateBounded<TcpSessionRecord>(new BoundedChannelOptions(batching.QueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });

            if (Enabled) EnsureStarted();
            else _Logging.Info(_Header + "TCP session history is off; the writer and the cleanup start when it is switched on");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Queue a closed connection's record for the background writer when its TCP history policy keeps it. Returns at
        /// once and never touches the database. <see cref="TcpSessionRecord.InstanceId"/> is set here.
        /// </summary>
        /// <param name="record">Record. Cannot be null.</param>
        /// <param name="decision">The connection's history decision
        /// (<see cref="HistoryPolicyResolver.Decide(HistoryPolicy, bool, double)"/>).</param>
        /// <returns>True when the record was queued; false when it was disabled, sampled out, or dropped because the queue
        /// was full, or when TCP session history is disabled.</returns>
        /// <exception cref="ArgumentNullException">Thrown when record is null.</exception>
        public bool Submit(TcpSessionRecord record, HistoryDecisionEnum decision)
        {
            ArgumentNullException.ThrowIfNull(record);
            if (!Enabled || decision == HistoryDecisionEnum.Disabled)
            {
                Interlocked.Increment(ref _Disabled);
                CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDisabled, record, 1);
                return false;
            }

            if (decision == HistoryDecisionEnum.SampledOut)
            {
                Interlocked.Increment(ref _SampledOut);
                CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistorySampledOut, record, 1);
                return false;
            }

            if (Volatile.Read(ref _LoopsStarted) == 0) EnsureStarted();
            record.InstanceId = InstanceId;
            Interlocked.Increment(ref _Pending);
            if (_Queue.Writer.TryWrite(record)) return true;

            Interlocked.Decrement(ref _Pending);
            Interlocked.Increment(ref _Dropped);
            CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, record, 1);
            return false;
        }

        /// <summary>
        /// Start the writer and the retention cleanup once; later calls do nothing. Called at construction when TCP session
        /// history is on, by <see cref="Submit"/>, and by the daemon when settings change.
        /// </summary>
        internal void EnsureStarted()
        {
            if (_Disposed) return;
            if (Interlocked.Exchange(ref _LoopsStarted, 1) == 1) return;
            TimeSpan firstCleanupDelay = HistoryCleanupSchedule.FirstDelay(TimeSpan.FromSeconds(_CleanupIntervalSeconds));
            _Logging.Info(_Header + "starting cleanup task: first run in " + (int)firstCleanupDelay.TotalSeconds + " seconds, then every " + _CleanupIntervalSeconds + " seconds");
            _CleanupTask = Task.Run(() => CleanupLoopAsync(firstCleanupDelay, _TokenSource.Token));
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
        /// Run retention cleanup immediately: delete records that closed more than
        /// <see cref="TcpSessionHistorySettings.RetentionDays"/> ago (nothing when it is 0).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        public async Task<int> RunCleanupAsync(CancellationToken token = default)
        {
            try
            {
                int retentionDays = _Settings.TcpSessionHistory?.RetentionDays ?? 0;
                if (retentionDays <= 0) return 0;

                DateTime cutoff = DateTime.UtcNow.AddDays(-retentionDays);
                CleanupProgress progress = new CleanupProgress(_CleanupPacer);
                int deleted = await _Client.TcpSessions.DeleteOlderThanAsync(cutoff, _CleanupPacer, token).ConfigureAwait(false);
                if (deleted > 0) _Logging.Info(_Header + "deleted " + deleted + " records older than " + retentionDays + " days" + progress.Describe());
                return deleted;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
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

        private async Task WriteBatchAsync(List<TcpSessionRecord> batch, CancellationToken token)
        {
            try
            {
                await _Client.TcpSessions.CreateManyAsync(batch, token).ConfigureAwait(false);
                Interlocked.Add(ref _Written, batch.Count);
                foreach (TcpSessionRecord record in batch) CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryWritten, record, 1);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && batch.Count > 1)
            {
                // Nothing of the batch was stored. Store the records one at a time so one bad record does not cost the
                // rest.
                _Logging.Warn(_Header + "failed to store a batch of " + batch.Count + " records, storing them one at a time: " + ex.Message);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "failed to store " + batch.Count + " TCP session(s): " + ex.Message);
                Interlocked.Add(ref _Dropped, batch.Count);
                foreach (TcpSessionRecord record in batch) CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, record, 1);
                return;
            }

            foreach (TcpSessionRecord record in batch)
            {
                try
                {
                    await _Client.TcpSessions.CreateAsync(record, token).ConfigureAwait(false);
                    Interlocked.Increment(ref _Written);
                    CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryWritten, record, 1);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "failed to store TCP session " + record.ConnectionGUID + ": " + ex.Message);
                    Interlocked.Increment(ref _Dropped);
                    CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, record, 1);
                }
            }
        }

        private void CountHistory(string name, TcpSessionRecord record, long count)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder == null || !recorder.Enabled) return;
            recorder.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(name, record.ListenerId, null, record.TcpEndpointIdentifier, null), count);
        }

        private async Task WriterLoopAsync(CancellationToken token)
        {
            ChannelReader<TcpSessionRecord> reader = _Queue.Reader;
            List<TcpSessionRecord> batch = new List<TcpSessionRecord>(_BatchSize);
            try
            {
                while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    batch.Clear();
                    while (batch.Count < _BatchSize && reader.TryRead(out TcpSessionRecord? record)) batch.Add(record);
                    if (batch.Count == 0) continue;

                    try
                    {
                        // Wait up to BatchMaxWaitMs for the batch to fill.
                        if (batch.Count < _BatchSize && _BatchMaxWaitMs > 0)
                        {
                            using (CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token))
                            {
                                wait.CancelAfter(_BatchMaxWaitMs);
                                try
                                {
                                    while (batch.Count < _BatchSize && await reader.WaitToReadAsync(wait.Token).ConfigureAwait(false))
                                    {
                                        while (batch.Count < _BatchSize && reader.TryRead(out TcpSessionRecord? record)) batch.Add(record);
                                    }
                                }
                                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                                {
                                    // The wait is over; write what there is.
                                }
                            }
                        }

                        await WriteBatchAsync(new List<TcpSessionRecord>(batch), token).ConfigureAwait(false);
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
                _Logging.Warn(_Header + "TCP session writer stopped: " + ex.Message);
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
                    delay = TimeSpan.FromSeconds(_CleanupIntervalSeconds);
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
