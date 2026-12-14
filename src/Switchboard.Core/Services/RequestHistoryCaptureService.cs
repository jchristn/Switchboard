#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Client;
    using Switchboard.Core.Database;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Service for capturing request history.
    /// Captures request/response data and manages retention policies. The gateway hands finished requests to
    /// <see cref="Submit"/>, which applies the endpoint's <see cref="HistoryPolicy"/> and queues the record; a single
    /// background writer stores queued records, so database writes never run on the request path. When the queue
    /// (<see cref="RequestHistorySettings.QueueCapacity"/>) is full, records are dropped. Thread-safe.
    /// </summary>
    public class RequestHistoryCaptureService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Event raised when a request is captured.
        /// </summary>
        public event EventHandler<RequestHistory>? RequestCaptured;

        /// <summary>
        /// Analytics recorder for the named counters this service counts (ANALYTICS.md, Counters); null counts nothing.
        /// </summary>
        public Switchboard.Core.Analytics.AnalyticsRecorder? Analytics { get; set; } = null;

        /// <summary>
        /// Records written to the database since startup.
        /// </summary>
        public long Written
        {
            get => Interlocked.Read(ref _Written);
        }

        /// <summary>
        /// Records not written because the request fell outside the endpoint's sample.
        /// </summary>
        public long SampledOut
        {
            get => Interlocked.Read(ref _SampledOut);
        }

        /// <summary>
        /// Records not written because history is disabled for the endpoint.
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
        /// Returns the secret the redaction hash key is derived from when <c>RequestHistory.Redaction.HashKey</c> is not
        /// set (v7.4.0): the daemon returns <c>Management.SecretEncryptionKey</c>. Null (the default) uses a per-process
        /// key when no hash key is set. See <see cref="HistoryRedactor.ResolveHashKey"/>.
        /// </summary>
        public Func<string?>? HashSecretSource { get; set; } = null;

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

        private readonly RequestHistorySettings _Settings;
        private readonly SwitchboardClient _Client;
        private LoggingModule _Logging;
        private readonly string _Header = "[RequestHistoryCaptureService] ";
        private readonly CancellationTokenSource _TokenSource;
        private readonly Task _CleanupTask;
        private readonly TimeSpan _FirstCleanupDelay;
        private readonly Channel<RequestCaptureContext> _Queue;
        private readonly int _QueueCapacity;
        private HistoryCleanupPacer _CleanupPacer = new HistoryCleanupPacer();
        private readonly Task _WriterTask;
        private long _Written = 0;
        private long _SampledOut = 0;
        private long _Disabled = 0;
        private long _Dropped = 0;
        private long _Pending = 0;
        private bool _Disposed = false;

        private static readonly JsonSerializerOptions _JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false
        };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate request history capture service.
        /// </summary>
        /// <param name="settings">Request history settings.</param>
        /// <param name="client">Switchboard client.</param>
        /// <param name="logging">Logging module.</param>
        public RequestHistoryCaptureService(
            RequestHistorySettings settings,
            SwitchboardClient client,
            LoggingModule logging)
            : this(settings, client, logging, HistoryCleanupSchedule.FirstDelay(TimeSpan.FromSeconds(settings?.CleanupIntervalSeconds ?? 0)))
        {
        }

        /// <summary>
        /// Instantiate request history capture service with a given delay before the first cleanup (tests).
        /// </summary>
        /// <param name="settings">Request history settings.</param>
        /// <param name="client">Switchboard client.</param>
        /// <param name="logging">Logging module.</param>
        /// <param name="firstCleanupDelay">Delay before the first cleanup; later cleanups follow the cleanup interval.</param>
        internal RequestHistoryCaptureService(
            RequestHistorySettings settings,
            SwitchboardClient client,
            LoggingModule logging,
            TimeSpan firstCleanupDelay)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Client = client ?? throw new ArgumentNullException(nameof(client));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _FirstCleanupDelay = firstCleanupDelay < TimeSpan.Zero ? TimeSpan.Zero : firstCleanupDelay;

            _TokenSource = new CancellationTokenSource();
            _QueueCapacity = _Settings.QueueCapacity;
            _CleanupPacer.PressureSource = () => QueueFill;

            // Wait mode is never waited on: Submit uses TryWrite, which fails at once when the queue is full.
            _Queue = Channel.CreateBounded<RequestCaptureContext>(new BoundedChannelOptions(_Settings.QueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });

            if (_Settings.Enable)
            {
                _Logging.Info(_Header + "starting cleanup task: first run in " + (int)_FirstCleanupDelay.TotalSeconds + " seconds, then every " + _Settings.CleanupIntervalSeconds + " seconds");
                _CleanupTask = Task.Run(() => CleanupLoopAsync(_TokenSource.Token));
                _WriterTask = Task.Run(() => WriterLoopAsync(_TokenSource.Token));
            }
            else
            {
                _Logging.Info(_Header + "request history capture is disabled");
                _CleanupTask = Task.CompletedTask;
                _WriterTask = Task.CompletedTask;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create a new request capture context.
        /// Call this when a request is received.
        /// </summary>
        /// <param name="requestId">Request ID.</param>
        /// <returns>Request capture context.</returns>
        public RequestCaptureContext BeginCapture(Guid requestId)
        {
            return new RequestCaptureContext(requestId);
        }

        /// <summary>
        /// Finish a request's capture and queue its record for the background writer, if the request's history
        /// policy keeps it. Returns at once and never touches the database. The policy is resolved by
        /// <see cref="HistoryPolicyResolver.Resolve"/> from the endpoint's <c>History</c> (from
        /// <see cref="RequestCaptureContext.Endpoint"/>), then <paramref name="listenerDefault"/>.
        /// </summary>
        /// <param name="context">Request capture context, with its status code set.</param>
        /// <param name="listenerDefault">History default of the listener the request arrived on; null when there is none.</param>
        /// <returns>True when the record was queued; false when it was disabled, sampled out, or dropped because the
        /// queue was full, or when request history is disabled globally.</returns>
        /// <exception cref="ArgumentNullException">Thrown when context is null.</exception>
        public bool Submit(RequestCaptureContext context, HistoryPolicy? listenerDefault = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (!_Settings.Enable || _Disposed) return false;

            context.Complete();
            HistoryPolicy policy = HistoryPolicyResolver.Resolve(context.Endpoint?.History, listenerDefault);
            context.Policy = policy;
            HistoryDecisionEnum decision = HistoryPolicyResolver.Decide(policy, context.StatusCode);
            if (decision == HistoryDecisionEnum.Disabled)
            {
                Interlocked.Increment(ref _Disabled);
                SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Disabled);
                CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDisabled, context.ListenerId, context.EndpointIdentifier, 1);
                return false;
            }

            if (decision == HistoryDecisionEnum.SampledOut)
            {
                Interlocked.Increment(ref _SampledOut);
                SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.SampledOut);
                CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistorySampledOut, context.ListenerId, context.EndpointIdentifier, 1);
                return false;
            }

            Interlocked.Increment(ref _Pending);
            if (_Queue.Writer.TryWrite(context)) return true;

            Interlocked.Decrement(ref _Pending);
            Interlocked.Increment(ref _Dropped);
            SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Dropped);
            CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, context.ListenerId, context.EndpointIdentifier, 1);
            return false;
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
        /// Complete request capture and store the record now, on the caller's task, without the endpoint's history
        /// policy or the queue. The gateway uses <see cref="Submit"/> instead.
        /// Per-endpoint and per-origin capture settings are read from the context.
        /// </summary>
        /// <param name="context">Request capture context with endpoint and origin configs.</param>
        /// <param name="token">Cancellation token. Do not pass a token that is cancelled when the response completes, or the write may be abandoned.</param>
        /// <returns>Captured request history record, or null when history is disabled or the write failed.</returns>
        /// <exception cref="ArgumentNullException">Thrown when context is null.</exception>
        public async Task<RequestHistory?> EndCaptureAsync(
            RequestCaptureContext context,
            CancellationToken token = default)
        {
            if (!_Settings.Enable)
                return null;

            if (context == null)
                throw new ArgumentNullException(nameof(context));

            context.Complete();
            return await WriteAsync(context, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Run retention cleanup immediately: delete records older than <see cref="RequestHistorySettings.RetentionDays"/>,
        /// then the oldest records beyond <see cref="RequestHistorySettings.MaxRecords"/> (newest kept, in list order).
        /// Both deletes are set-based, in short statements paced by <see cref="CleanupPacer"/>, so the history writers
        /// keep the database while a large backlog is trimmed.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records deleted.</returns>
        public async Task<int> RunCleanupAsync(CancellationToken token = default)
        {
            int totalDeleted = 0;

            try
            {
                // Delete records older than retention period
                if (_Settings.RetentionDays > 0)
                {
                    DateTime cutoff = DateTime.UtcNow.AddDays(-_Settings.RetentionDays);
                    CleanupProgress progress = new CleanupProgress(_CleanupPacer);
                    int deleted = await _Client.RequestHistory.DeleteOlderThanAsync(cutoff, _CleanupPacer, token).ConfigureAwait(false);
                    totalDeleted += deleted;

                    if (deleted > 0)
                    {
                        _Logging.Info(_Header + "deleted " + deleted + " records older than " + _Settings.RetentionDays + " days" + progress.Describe());
                    }
                }

                // Delete the oldest records beyond the newest MaxRecords.
                if (_Settings.MaxRecords > 0)
                {
                    CleanupProgress progress = new CleanupProgress(_CleanupPacer);
                    int deleted = await _Client.RequestHistory.DeleteOldestBeyondAsync(_Settings.MaxRecords, _CleanupPacer, token).ConfigureAwait(false);
                    totalDeleted += deleted;

                    if (deleted > 0)
                    {
                        _Logging.Info(_Header + "deleted " + deleted + " excess records (max: " + _Settings.MaxRecords + ")" + progress.Describe());
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "cleanup failed: " + ex.Message);
            }

            return totalDeleted;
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

        private async Task<RequestHistory?> WriteAsync(RequestCaptureContext context, CancellationToken token)
        {
            try
            {
                RequestHistory history = await BuildRecordAsync(context, new ConfigLookup(), token).ConfigureAwait(false);
                RequestHistory saved = await _Client.RequestHistory.CreateAsync(history, token).ConfigureAwait(false);

                Interlocked.Increment(ref _Written);
                SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Written);
                RequestCaptured?.Invoke(this, saved);

                return saved;
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "failed to capture request: " + ex.Message);
                return null;
            }
        }

        private async Task<RequestHistory> BuildRecordAsync(RequestCaptureContext context, ConfigLookup lookup, CancellationToken token)
        {
            // Endpoint and origin configs are read from the database for their current capture settings, once per
            // identifier per batch.
            Models.ApiEndpointConfig? endpointConfig = await lookup.EndpointAsync(_Client, context.EndpointIdentifier, token).ConfigureAwait(false);
            Models.OriginServerConfig? originConfig = await lookup.OriginAsync(_Client, context.OriginIdentifier, token).ConfigureAwait(false);

            // OR logic: if global OR endpoint OR origin has it enabled, capture
            bool captureRequestHeaders = _Settings.CaptureRequestHeaders
                || (endpointConfig?.CaptureRequestHeaders == true)
                || (originConfig?.CaptureRequestHeaders == true);
            bool captureResponseHeaders = _Settings.CaptureResponseHeaders
                || (endpointConfig?.CaptureResponseHeaders == true)
                || (originConfig?.CaptureResponseHeaders == true);
            bool captureRequestBody = _Settings.CaptureRequestBody
                || (endpointConfig?.CaptureRequestBody == true)
                || (originConfig?.CaptureRequestBody == true);
            bool captureResponseBody = _Settings.CaptureResponseBody
                || (endpointConfig?.CaptureResponseBody == true)
                || (originConfig?.CaptureResponseBody == true);

            // The decision hook can keep one request's bodies out of history whatever the settings (plan D8).
            if (!context.CaptureBodies)
            {
                captureRequestBody = false;
                captureResponseBody = false;
            }

            // Max size: take the largest configured value
            int maxRequestBodySize = Math.Max(
                _Settings.MaxRequestBodySize,
                Math.Max(endpointConfig?.MaxCaptureRequestBodySize ?? 0, originConfig?.MaxCaptureRequestBodySize ?? 0));
            int maxResponseBodySize = Math.Max(
                _Settings.MaxResponseBodySize,
                Math.Max(endpointConfig?.MaxCaptureResponseBodySize ?? 0, originConfig?.MaxCaptureResponseBodySize ?? 0));

            // Redaction (v7.4.0) runs here, once, so every reader of the record sees the same values: the built-in
            // credential redaction, then the global rules and the policy's rules.
            HistoryPolicy policy = context.Policy ?? HistoryPolicyResolver.Resolve(context.Endpoint?.History);
            HistoryRedactor redactor = HistoryRedactor.Create(_Settings.Redaction, policy, HashSecretSource?.Invoke());

            RequestHistory history = new RequestHistory(context.RequestId)
            {
                TimestampUtc = context.StartTimeUtc,
                HttpMethod = context.HttpMethod ?? "GET",
                RequestPath = redactor.RedactPath(context.RequestPath ?? "/") ?? "/",
                QueryString = redactor.RedactQuery(context.QueryString, context.Endpoint),
                EndpointIdentifier = context.EndpointIdentifier,
                EndpointGUID = endpointConfig?.GUID,
                OriginIdentifier = context.OriginIdentifier,
                OriginGUID = originConfig?.GUID,
                ClientIp = redactor.HasRules ? FitClientIp(redactor.RedactClientIp(context.ClientIp)) : context.ClientIp,
                ListenerId = context.ListenerId,
                RequestBodySize = context.RequestBodySize,
                StatusCode = context.StatusCode,
                ResponseBodySize = context.ResponseBodySize,
                DurationMs = context.DurationMs,
                WasAuthenticated = context.WasAuthenticated,
                ErrorMessage = context.ErrorMessage,
                Success = context.StatusCode >= 200 && context.StatusCode < 400
            };

            // Capture request headers if enabled
            if (captureRequestHeaders && context.RequestHeaders != null)
            {
                history.RequestHeaders = JsonSerializer.Serialize(redactor.RedactHeaders(context.RequestHeaders, RedactionTargetEnum.RequestHeader, context.Endpoint), _JsonOptions);
            }

            // Capture response headers if enabled
            if (captureResponseHeaders && context.ResponseHeaders != null)
            {
                history.ResponseHeaders = JsonSerializer.Serialize(redactor.RedactHeaders(context.ResponseHeaders, RedactionTargetEnum.ResponseHeader, context.Endpoint), _JsonOptions);
            }

            // Capture request body if enabled and within size limit
            if (captureRequestBody &&
                context.RequestBody != null &&
                context.RequestBodySize <= maxRequestBodySize)
            {
                history.RequestBody = redactor.RedactBody(context.RequestBody, RedactionTargetEnum.RequestBody);
            }

            // Capture response body if enabled and within size limit
            if (captureResponseBody &&
                context.ResponseBody != null &&
                context.ResponseBodySize <= maxResponseBodySize)
            {
                history.ResponseBody = redactor.RedactBody(context.ResponseBody, RedactionTargetEnum.ResponseBody);
            }

            if (redactor.Marks != null) history.Redactions = new List<HistoryRedactionMark>(redactor.Marks);

            if (context.Tags != null && context.Tags.Count > 0)
                history.Tags = new Dictionary<string, string>(context.Tags, StringComparer.Ordinal);

            return history;
        }

        // The client_ip column holds 45 characters (PostgreSQL VARCHAR(45)); a Replace rule could produce more.
        private static string? FitClientIp(string? value)
        {
            if (value == null || value.Length <= 45) return value;
            return value.Substring(0, 45);
        }

        private async Task WriteBatchAsync(List<RequestCaptureContext> batch, CancellationToken token)
        {
            ConfigLookup lookup = new ConfigLookup();
            List<RequestHistory> records = new List<RequestHistory>(batch.Count);
            foreach (RequestCaptureContext context in batch)
            {
                try
                {
                    records.Add(await BuildRecordAsync(context, lookup, token).ConfigureAwait(false));
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "failed to capture request: " + ex.Message);
                    CountDropped(1);
                    CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, context.ListenerId, context.EndpointIdentifier, 1);
                }
            }

            if (records.Count == 0) return;

            try
            {
                await _Client.RequestHistory.CreateManyAsync(records, token).ConfigureAwait(false);
                Interlocked.Add(ref _Written, records.Count);
                SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Written, records.Count);
                foreach (RequestHistory record in records) CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryWritten, record.ListenerId, record.EndpointIdentifier, 1);
                RaiseCaptured(records);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested && records.Count > 1)
            {
                // Nothing of the batch was stored. Store the records one at a time so one bad record does not
                // cost the rest.
                _Logging.Warn(_Header + "failed to store a batch of " + records.Count + " records, storing them one at a time: " + ex.Message);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "failed to capture " + records.Count + " request(s): " + ex.Message);
                CountDropped(records.Count);
                foreach (RequestHistory record in records) CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, record.ListenerId, record.EndpointIdentifier, 1);
                return;
            }

            foreach (RequestHistory record in records)
            {
                try
                {
                    RequestHistory saved = await _Client.RequestHistory.CreateAsync(record, token).ConfigureAwait(false);
                    Interlocked.Increment(ref _Written);
                    SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Written);
                    CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryWritten, record.ListenerId, record.EndpointIdentifier, 1);
                    RequestCaptured?.Invoke(this, saved);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "failed to capture request: " + ex.Message);
                    CountDropped(1);
                    CountHistory(Switchboard.Core.Analytics.AnalyticsCounterNames.HistoryDropped, record.ListenerId, record.EndpointIdentifier, 1);
                }
            }
        }

        private void RaiseCaptured(List<RequestHistory> records)
        {
            EventHandler<RequestHistory>? handler = RequestCaptured;
            if (handler == null) return;
            foreach (RequestHistory record in records)
            {
                try
                {
                    handler(this, record);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "request captured handler failed: " + ex.Message);
                }
            }
        }

        private void CountHistory(string name, string? listener, string? endpoint, long count)
        {
            Switchboard.Core.Analytics.AnalyticsRecorder? recorder = Analytics;
            if (recorder == null || !recorder.Enabled) return;
            recorder.AddCounter(new Switchboard.Core.Analytics.AnalyticsCounterKey(name, listener, endpoint, null, null), count);
        }

        private void CountDropped(int count)
        {
            Interlocked.Add(ref _Dropped, count);
            SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Dropped, count);
        }

        private async Task WriterLoopAsync(CancellationToken token)
        {
            ChannelReader<RequestCaptureContext> reader = _Queue.Reader;
            int batchSize = _Settings.BatchSize;
            int maxWaitMs = _Settings.BatchMaxWaitMs;
            List<RequestCaptureContext> batch = new List<RequestCaptureContext>(batchSize);
            try
            {
                while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    batch.Clear();
                    while (batch.Count < batchSize && reader.TryRead(out RequestCaptureContext? context)) batch.Add(context);
                    if (batch.Count == 0) continue;

                    try
                    {
                        // Wait up to BatchMaxWaitMs for the batch to fill.
                        if (batch.Count < batchSize && maxWaitMs > 0)
                        {
                            using (CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token))
                            {
                                wait.CancelAfter(maxWaitMs);
                                try
                                {
                                    while (batch.Count < batchSize && await reader.WaitToReadAsync(wait.Token).ConfigureAwait(false))
                                    {
                                        while (batch.Count < batchSize && reader.TryRead(out RequestCaptureContext? context)) batch.Add(context);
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
                _Logging.Warn(_Header + "history writer stopped: " + ex.Message);
            }
        }

        private async Task CleanupLoopAsync(CancellationToken token)
        {
            TimeSpan delay = _FirstCleanupDelay;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    delay = TimeSpan.FromSeconds(_Settings.CleanupIntervalSeconds);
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
                        _WriterTask.Wait(TimeSpan.FromSeconds(5));
                    }
                    catch
                    {
                        // Ignore errors on dispose
                    }
                    _TokenSource.Cancel();
                    try
                    {
                        _CleanupTask.Wait(TimeSpan.FromSeconds(5));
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
