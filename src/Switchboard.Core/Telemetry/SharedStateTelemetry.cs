#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using Switchboard.Core.SharedState;

    /// <summary>
    /// Instruments for the shared state store and the features built on it: shared rate limits and learned affinity.
    /// Uses the process-wide <see cref="SwitchboardTelemetry.Meter"/> and <see cref="SwitchboardTelemetry.ActivitySource"/>.
    /// Labels are store names, operation names, outcomes, and endpoint identifiers only; keys and values never become
    /// labels or span attributes. Recording is best-effort and never throws. Thread-safe.
    /// </summary>
    public static class SharedStateTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_shared_state_operations_total</c>.
        /// </summary>
        public static class OperationOutcome
        {
            /// <summary>The operation completed.</summary>
            public const string Success = "success";
            /// <summary>The store could not be reached, timed out, or refused the command.</summary>
            public const string Failure = "failure";
            /// <summary>The caller cancelled the operation (for example, the client disconnected).</summary>
            public const string Cancelled = "cancelled";
        }

        /// <summary>
        /// Values of the <c>outcome</c> label on <c>switchboard_affinity_learned_hits_total</c>.
        /// </summary>
        public static class LearnedOutcome
        {
            /// <summary>The request's key value was recorded and its origin was selected.</summary>
            public const string Hit = "hit";
            /// <summary>The request carried a key value that was not recorded (or the store could not be read).</summary>
            public const string Miss = "miss";
            /// <summary>The recorded origin was not available; another origin was selected, and the entry was removed (or kept,
            /// with <c>Affinity.LearnedOnOriginUnavailable</c> <c>Keep</c>).</summary>
            public const string OriginUnavailable = "origin_unavailable";
            /// <summary>The store could not be read and the origin came from this instance's own memory
            /// (<c>Affinity.LearnedOnStoreFailure</c> <c>LocalFallback</c>, 7.2.0).</summary>
            public const string LocalFallback = "local_fallback";
        }

        /// <summary>
        /// Values of the <c>action</c> label on <c>switchboard_rate_limit_store_failures_total</c>.
        /// </summary>
        public static class StoreFailureAction
        {
            /// <summary>The request was counted by this instance's own token bucket instead.</summary>
            public const string LocalFallback = "local_fallback";
            /// <summary>The request was let through without a limit.</summary>
            public const string FailOpen = "fail_open";
        }

        #endregion

        #region Private-Members

        private static readonly Counter<long> _OperationsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_shared_state_operations_total", "{operation}", "Shared state store operations, by store, operation (get, set, setnx, incr, expire, del, ping), and outcome (success, failure, cancelled).");
        private static readonly Histogram<double> _OperationDurationSeconds = SwitchboardTelemetry.Meter.CreateHistogram<double>(
            "switchboard_shared_state_operation_duration_seconds", "s", "Latency of shared state store operations in seconds, by store and operation.");
        private static readonly Counter<long> _RateLimitStoreFailuresTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_rate_limit_store_failures_total", "requests", "Requests on endpoints with a shared rate limit whose store could not be used, by endpoint and action (local_fallback, fail_open).");
        private static readonly Counter<long> _AffinityLearnedTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_affinity_learned_total", "{entry}", "Affinity entries learned from an origin response header, by endpoint.");
        private static readonly Counter<long> _AffinityLearnedHitsTotal = SwitchboardTelemetry.Meter.CreateCounter<long>(
            "switchboard_affinity_learned_hits_total", "requests", "Requests carrying a learned affinity key, by endpoint and outcome (hit, miss, origin_unavailable, local_fallback).");

        private static ISharedStateStore? _Store = null;

        #endregion

        #region Constructors-and-Factories

        static SharedStateTelemetry()
        {
            SwitchboardTelemetry.Meter.CreateObservableGauge<long>("switchboard_shared_state_up", ObserveUp, null, "Shared state store health, 1 when it can serve operations else 0, by store.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set the store reported by <c>switchboard_shared_state_up</c>. Null reports nothing.
        /// </summary>
        /// <param name="store">The store; may be null.</param>
        public static void SetStore(ISharedStateStore? store)
        {
            _Store = store;
        }

        /// <summary>
        /// Stop reporting a store, when it is the one reported. Another store set since is left in place.
        /// </summary>
        /// <param name="store">The store; null does nothing.</param>
        public static void ClearStore(ISharedStateStore? store)
        {
            if (store == null) return;
            System.Threading.Interlocked.CompareExchange(ref _Store, null, store);
        }

        /// <summary>
        /// Start a client span for a store operation, named <c>{store} sharedstate.{operation}</c> (for example
        /// <c>redis sharedstate.incr</c>). The key is never recorded.
        /// </summary>
        /// <param name="store">Store name.</param>
        /// <param name="operation">Operation name.</param>
        /// <returns>The span, or null when nobody listens or tracing fails.</returns>
        public static Activity? StartOperation(string store, string operation)
        {
            try
            {
                Activity? activity = SwitchboardTelemetry.ActivitySource.StartActivity(store + " sharedstate." + operation, ActivityKind.Client);
                if (activity != null)
                {
                    activity.SetTag("db.system", store);
                    activity.SetTag("db.operation", operation);
                }
                return activity;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Record the end of a store operation: the counter, the latency histogram, and the span status.
        /// </summary>
        /// <param name="activity">Span from <see cref="StartOperation(string, string)"/>; may be null.</param>
        /// <param name="store">Store name.</param>
        /// <param name="operation">Operation name.</param>
        /// <param name="outcome">Outcome; see <see cref="OperationOutcome"/>.</param>
        /// <param name="seconds">Latency in seconds.</param>
        /// <param name="error">Error description for the span when the operation failed; may be null. Must not contain keys or values.</param>
        public static void EndOperation(Activity? activity, string store, string operation, string outcome, double seconds, string? error)
        {
            try
            {
                KeyValuePair<string, object?> storeTag = new KeyValuePair<string, object?>("store", store);
                KeyValuePair<string, object?> operationTag = new KeyValuePair<string, object?>("operation", operation);
                _OperationsTotal.Add(1, storeTag, operationTag, new KeyValuePair<string, object?>("outcome", outcome));
                _OperationDurationSeconds.Record(seconds, storeTag, operationTag);
                if (activity != null)
                {
                    activity.SetTag("switchboard.shared_state.outcome", outcome);
                    if (outcome == OperationOutcome.Success) activity.SetStatus(ActivityStatusCode.Ok);
                    else activity.SetStatus(ActivityStatusCode.Error, error ?? outcome);
                    activity.Dispose();
                }
            }
            catch (Exception)
            {
                // Instrumentation never affects traffic.
            }
        }

        /// <summary>
        /// Record a request on an endpoint with a shared rate limit whose store could not be used.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="action">Action taken; see <see cref="StoreFailureAction"/>.</param>
        public static void RecordRateLimitStoreFailure(string endpoint, string action)
        {
            try
            {
                _RateLimitStoreFailuresTotal.Add(1,
                    new KeyValuePair<string, object?>("endpoint", endpoint),
                    new KeyValuePair<string, object?>("action", action));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record an affinity entry learned from an origin response header.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        public static void RecordAffinityLearned(string endpoint)
        {
            try
            {
                _AffinityLearnedTotal.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Record the outcome for a request that carried a learned affinity key.
        /// </summary>
        /// <param name="endpoint">Endpoint identifier.</param>
        /// <param name="outcome">Outcome; see <see cref="LearnedOutcome"/>.</param>
        public static void RecordAffinityLearnedHit(string endpoint, string outcome)
        {
            try
            {
                _AffinityLearnedHitsTotal.Add(1,
                    new KeyValuePair<string, object?>("endpoint", endpoint),
                    new KeyValuePair<string, object?>("outcome", outcome));
            }
            catch (Exception)
            {
            }
        }

        #endregion

        #region Private-Methods

        private static IEnumerable<Measurement<long>> ObserveUp()
        {
            ISharedStateStore? store = _Store;
            if (store == null) yield break;
            bool up;
            try
            {
                up = store.IsAvailable;
            }
            catch (Exception)
            {
                up = false;
            }
            yield return new Measurement<long>(up ? 1 : 0, new KeyValuePair<string, object?>("store", store.Name));
        }

        #endregion
    }
}
