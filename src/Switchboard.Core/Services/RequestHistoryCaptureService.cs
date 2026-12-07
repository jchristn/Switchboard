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
        private readonly Channel<RequestCaptureContext> _Queue;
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
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Client = client ?? throw new ArgumentNullException(nameof(client));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));

            _TokenSource = new CancellationTokenSource();

            // Wait mode is never waited on: Submit uses TryWrite, which fails at once when the queue is full.
            _Queue = Channel.CreateBounded<RequestCaptureContext>(new BoundedChannelOptions(_Settings.QueueCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false
            });

            if (_Settings.Enable)
            {
                _Logging.Info(_Header + "starting cleanup task with interval " + _Settings.CleanupIntervalSeconds + " seconds");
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
            HistoryDecisionEnum decision = HistoryPolicyResolver.Decide(policy, context.StatusCode);
            if (decision == HistoryDecisionEnum.Disabled)
            {
                Interlocked.Increment(ref _Disabled);
                SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Disabled);
                return false;
            }

            if (decision == HistoryDecisionEnum.SampledOut)
            {
                Interlocked.Increment(ref _SampledOut);
                SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.SampledOut);
                return false;
            }

            Interlocked.Increment(ref _Pending);
            if (_Queue.Writer.TryWrite(context)) return true;

            Interlocked.Decrement(ref _Pending);
            Interlocked.Increment(ref _Dropped);
            SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Dropped);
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
        /// Run retention cleanup immediately.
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
                    int deleted = await _Client.RequestHistory.DeleteOlderThanAsync(cutoff, token).ConfigureAwait(false);
                    totalDeleted += deleted;

                    if (deleted > 0)
                    {
                        _Logging.Info(_Header + "deleted " + deleted + " records older than " + _Settings.RetentionDays + " days");
                    }
                }

                // Delete excess records if over max
                if (_Settings.MaxRecords > 0)
                {
                    long currentCount = await _Client.RequestHistory.CountAsync(token).ConfigureAwait(false);
                    if (currentCount > _Settings.MaxRecords)
                    {
                        int toDelete = (int)(currentCount - _Settings.MaxRecords);

                        // Delete the oldest records, one bounded page (at most 1000) at a time.
                        int remaining = toDelete;
                        while (remaining > 0)
                        {
                            RequestHistoryEnumerationQuery oldestQuery = new RequestHistoryEnumerationQuery();
                            oldestQuery.Ordering = EnumerationOrderEnum.CreatedAscending;
                            oldestQuery.MaxResults = remaining;
                            EnumerationResult<RequestHistory> oldest = await _Client.RequestHistory.EnumerateAsync(oldestQuery, token).ConfigureAwait(false);
                            if (oldest.Objects.Count == 0) break;

                            foreach (RequestHistory record in oldest.Objects)
                            {
                                await _Client.RequestHistory.DeleteByGuidAsync(record.RequestId, token).ConfigureAwait(false);
                                totalDeleted++;
                                remaining--;
                            }
                        }

                        if (toDelete > 0)
                        {
                            _Logging.Info(_Header + "deleted " + toDelete + " excess records (max: " + _Settings.MaxRecords + ")");
                        }
                    }
                }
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
                // Load endpoint and origin configs from database to get current capture settings
                Models.ApiEndpointConfig? endpointConfig = null;
                Models.OriginServerConfig? originConfig = null;

                if (!String.IsNullOrEmpty(context.EndpointIdentifier))
                {
                    try
                    {
                        endpointConfig = await _Client.ApiEndpoints.GetByIdentifierAsync(context.EndpointIdentifier, token).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore errors loading endpoint config
                    }
                }

                if (!String.IsNullOrEmpty(context.OriginIdentifier))
                {
                    try
                    {
                        originConfig = await _Client.OriginServers.GetByIdentifierAsync(context.OriginIdentifier, token).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore errors loading origin config
                    }
                }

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

                // Max size: take the largest configured value
                int maxRequestBodySize = Math.Max(
                    _Settings.MaxRequestBodySize,
                    Math.Max(endpointConfig?.MaxCaptureRequestBodySize ?? 0, originConfig?.MaxCaptureRequestBodySize ?? 0));
                int maxResponseBodySize = Math.Max(
                    _Settings.MaxResponseBodySize,
                    Math.Max(endpointConfig?.MaxCaptureResponseBodySize ?? 0, originConfig?.MaxCaptureResponseBodySize ?? 0));

                RequestHistory history = new RequestHistory(context.RequestId)
                {
                    TimestampUtc = context.StartTimeUtc,
                    HttpMethod = context.HttpMethod ?? "GET",
                    RequestPath = context.RequestPath ?? "/",
                    QueryString = SecretRedactor.RedactQuery(context.QueryString, context.Endpoint),
                    EndpointIdentifier = context.EndpointIdentifier,
                    EndpointGUID = endpointConfig?.GUID,
                    OriginIdentifier = context.OriginIdentifier,
                    OriginGUID = originConfig?.GUID,
                    ClientIp = context.ClientIp,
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
                    history.RequestHeaders = JsonSerializer.Serialize(SecretRedactor.RedactHeaders(context.RequestHeaders, context.Endpoint), _JsonOptions);
                }

                // Capture response headers if enabled
                if (captureResponseHeaders && context.ResponseHeaders != null)
                {
                    history.ResponseHeaders = JsonSerializer.Serialize(SecretRedactor.RedactHeaders(context.ResponseHeaders, context.Endpoint), _JsonOptions);
                }

                // Capture request body if enabled and within size limit
                if (captureRequestBody &&
                    context.RequestBody != null &&
                    context.RequestBodySize <= maxRequestBodySize)
                {
                    history.RequestBody = context.RequestBody;
                }

                // Capture response body if enabled and within size limit
                if (captureResponseBody &&
                    context.ResponseBody != null &&
                    context.ResponseBodySize <= maxResponseBodySize)
                {
                    history.ResponseBody = context.ResponseBody;
                }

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

        private async Task WriterLoopAsync(CancellationToken token)
        {
            ChannelReader<RequestCaptureContext> reader = _Queue.Reader;
            try
            {
                while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (reader.TryRead(out RequestCaptureContext? context))
                    {
                        try
                        {
                            RequestHistory? saved = await WriteAsync(context, token).ConfigureAwait(false);
                            if (saved == null)
                            {
                                Interlocked.Increment(ref _Dropped);
                                SwitchboardTelemetry.RecordHistoryRecord(TelemetryLabels.HistoryOutcome.Dropped);
                            }
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _Pending);
                        }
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
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(_Settings.CleanupIntervalSeconds), token).ConfigureAwait(false);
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
