#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Analytics;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Wraps a shared state store with telemetry: every operation gets a span named <c>{store} sharedstate.{operation}</c>,
    /// a count in <c>switchboard_shared_state_operations_total</c> by operation and outcome, and a latency sample in
    /// <c>switchboard_shared_state_operation_duration_seconds</c>. Behavior, results, and exceptions are the inner
    /// store's. With <see cref="Analytics"/> set, every operation is also counted in the analytics counters
    /// <c>SharedStoreOperations</c>, <c>SharedStoreFailures</c>, and <c>SharedStoreMicroseconds</c>. Thread-safe when the
    /// inner store is.
    /// </summary>
    public sealed class InstrumentedSharedStateStore : ISharedStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => _Inner.Name;

        /// <inheritdoc />
        public bool IsShared => _Inner.IsShared;

        /// <inheritdoc />
        public bool IsAvailable => _Inner.IsAvailable;

        /// <summary>
        /// The wrapped store. Never null.
        /// </summary>
        public ISharedStateStore Inner => _Inner;

        /// <summary>
        /// Analytics recorder that counts the operations; null counts nothing.
        /// </summary>
        public AnalyticsRecorder? Analytics { get; set; } = null;

        #endregion

        #region Private-Members

        private static readonly AnalyticsCounterKey _OperationsKey = new AnalyticsCounterKey(AnalyticsCounterNames.SharedStoreOperations, null, null, null, null);
        private static readonly AnalyticsCounterKey _FailuresKey = new AnalyticsCounterKey(AnalyticsCounterNames.SharedStoreFailures, null, null, null, null);
        private static readonly AnalyticsCounterKey _MicrosecondsKey = new AnalyticsCounterKey(AnalyticsCounterNames.SharedStoreMicroseconds, null, null, null, null);

        private readonly ISharedStateStore _Inner;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">Store to wrap. Cannot be null. Disposed with this instance.</param>
        /// <exception cref="ArgumentNullException">Thrown when inner is null.</exception>
        public InstrumentedSharedStateStore(ISharedStateStore inner)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<bool> PingAsync(CancellationToken token = default)
        {
            Activity? activity = SharedStateTelemetry.StartOperation(Name, "ping");
            long start = Stopwatch.GetTimestamp();
            try
            {
                bool ok = await _Inner.PingAsync(token).ConfigureAwait(false);
                End(activity, "ping", ok ? SharedStateTelemetry.OperationOutcome.Success : SharedStateTelemetry.OperationOutcome.Failure, start, ok ? null : "no answer");
                return ok;
            }
            catch (Exception e)
            {
                End(activity, "ping", OutcomeOf(e), start, e.GetType().Name);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<string?> GetAsync(string key, CancellationToken token = default)
        {
            Activity? activity = SharedStateTelemetry.StartOperation(Name, "get");
            long start = Stopwatch.GetTimestamp();
            try
            {
                string? value = await _Inner.GetAsync(key, token).ConfigureAwait(false);
                activity?.SetTag("switchboard.shared_state.found", value != null);
                End(activity, "get", SharedStateTelemetry.OperationOutcome.Success, start, null);
                return value;
            }
            catch (Exception e)
            {
                End(activity, "get", OutcomeOf(e), start, e.GetType().Name);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task SetAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            Activity? activity = SharedStateTelemetry.StartOperation(Name, "set");
            long start = Stopwatch.GetTimestamp();
            try
            {
                await _Inner.SetAsync(key, value, timeToLive, token).ConfigureAwait(false);
                End(activity, "set", SharedStateTelemetry.OperationOutcome.Success, start, null);
            }
            catch (Exception e)
            {
                End(activity, "set", OutcomeOf(e), start, e.GetType().Name);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<bool> RefreshAsync(string key, TimeSpan timeToLive, CancellationToken token = default)
        {
            Activity? activity = SharedStateTelemetry.StartOperation(Name, "expire");
            long start = Stopwatch.GetTimestamp();
            try
            {
                bool found = await _Inner.RefreshAsync(key, timeToLive, token).ConfigureAwait(false);
                activity?.SetTag("switchboard.shared_state.found", found);
                End(activity, "expire", SharedStateTelemetry.OperationOutcome.Success, start, null);
                return found;
            }
            catch (Exception e)
            {
                End(activity, "expire", OutcomeOf(e), start, e.GetType().Name);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetIfAbsentAsync(string key, string value, TimeSpan timeToLive, CancellationToken token = default)
        {
            Activity? activity = SharedStateTelemetry.StartOperation(Name, "setnx");
            long start = Stopwatch.GetTimestamp();
            try
            {
                bool written = await _Inner.SetIfAbsentAsync(key, value, timeToLive, token).ConfigureAwait(false);
                activity?.SetTag("switchboard.shared_state.written", written);
                End(activity, "setnx", SharedStateTelemetry.OperationOutcome.Success, start, null);
                return written;
            }
            catch (Exception e)
            {
                End(activity, "setnx", OutcomeOf(e), start, e.GetType().Name);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string key, long amount, TimeSpan timeToLive, CancellationToken token = default)
        {
            Activity? activity = SharedStateTelemetry.StartOperation(Name, "incr");
            long start = Stopwatch.GetTimestamp();
            try
            {
                long value = await _Inner.IncrementAsync(key, amount, timeToLive, token).ConfigureAwait(false);
                End(activity, "incr", SharedStateTelemetry.OperationOutcome.Success, start, null);
                return value;
            }
            catch (Exception e)
            {
                End(activity, "incr", OutcomeOf(e), start, e.GetType().Name);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string key, CancellationToken token = default)
        {
            Activity? activity = SharedStateTelemetry.StartOperation(Name, "del");
            long start = Stopwatch.GetTimestamp();
            try
            {
                bool deleted = await _Inner.DeleteAsync(key, token).ConfigureAwait(false);
                End(activity, "del", SharedStateTelemetry.OperationOutcome.Success, start, null);
                return deleted;
            }
            catch (Exception e)
            {
                End(activity, "del", OutcomeOf(e), start, e.GetType().Name);
                throw;
            }
        }

        /// <summary>
        /// Dispose the wrapped store.
        /// </summary>
        public void Dispose()
        {
            _Inner.Dispose();
        }

        #endregion

        #region Private-Methods

        private void End(Activity? activity, string operation, string outcome, long start, string? error)
        {
            TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
            SharedStateTelemetry.EndOperation(activity, Name, operation, outcome, elapsed.TotalSeconds, error);
            AnalyticsRecorder? recorder = Analytics;
            if (recorder == null) return;
            recorder.AddCounter(_OperationsKey);
            recorder.AddCounter(_MicrosecondsKey, elapsed.Ticks / TimeSpan.TicksPerMicrosecond);
            if (outcome == SharedStateTelemetry.OperationOutcome.Failure) recorder.AddCounter(_FailuresKey);
        }

        private static string OutcomeOf(Exception e)
        {
            return e is OperationCanceledException
                ? SharedStateTelemetry.OperationOutcome.Cancelled
                : SharedStateTelemetry.OperationOutcome.Failure;
        }

        #endregion
    }
}
