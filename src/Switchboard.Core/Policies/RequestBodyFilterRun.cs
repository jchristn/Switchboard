#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Services;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// How a request body filter run ended (plan item SB-12).
    /// </summary>
    internal enum RequestBodyFilterOutcomeEnum
    {
        /// <summary>Not started or still running.</summary>
        None,
        /// <summary>The filter passed the whole body.</summary>
        Pass,
        /// <summary>The filter threw <see cref="GatewayRequestBodyRejectedException"/>.</summary>
        Reject,
        /// <summary>The filter failed: an exception, a null stream, a wrong length (Inspect), or a timeout (in memory).</summary>
        Error,
        /// <summary>The body did not complete for a reason outside the filter: the client went away, the idle timeout,
        /// the size limit, a body that cannot be decoded, or the origin connection failed.</summary>
        Cancelled
    }

    /// <summary>
    /// Thrown in place of a filter's own exception when a filter rejects or fails, so nothing the filter said reaches the
    /// transport's error messages or the logs. Internal to the gateway.
    /// </summary>
    internal sealed class RequestBodyFilterException : Exception
    {
        internal RequestBodyFilterException()
            : base("The request body filter stopped the body.")
        {
        }
    }

    /// <summary>
    /// Thrown when the hook buffer budget cannot hold the filtered output of a body already in memory.
    /// </summary>
    internal sealed class RequestBodyFilterOverBudgetException : Exception
    {
        internal RequestBodyFilterOverBudgetException()
            : base("The hook buffer budget cannot hold the filtered request body.")
        {
        }
    }

    /// <summary>
    /// The request body filter a decision asked for (plan item SB-12): the delegate, resolved once when the decision was
    /// accepted, and its mode. One per request.
    /// </summary>
    internal sealed class RequestBodyFilterPlan
    {
        internal GatewayRequestBodyFilterModeEnum Mode { get; set; } = GatewayRequestBodyFilterModeEnum.Inspect;

        internal Func<GatewayRequestBodyContext, Stream, Stream> Filter { get; set; } = (_, s) => s;

        internal string? HandlerKey { get; set; } = null;

        internal object? State { get; set; } = null;

        internal int TimeoutMs { get; set; } = SwitchboardCallbacks.DefaultHookTimeoutMs;

        /// <summary>
        /// The run that filtered (or is filtering) the body, once one started; null before.
        /// </summary>
        internal RequestBodyFilterRun? Run { get; set; } = null;
    }

    /// <summary>
    /// One run of a request body filter over one body (plan item SB-12): creates the filter over a
    /// <see cref="RequestBodyFilterInput"/>, reads its output into a sink (the origin connection, or memory), enforces the
    /// <c>Inspect</c> length rule and the output limit, tells the filter's own failures from those of the client's body, and
    /// records the outcome and the hook telemetry once (<c>hook="request_body"</c>, one span per body). Thread-safe for the
    /// reads of its outcome; one run at a time.
    /// </summary>
    internal sealed class RequestBodyFilterRun
    {
        #region Internal-Members

        /// <summary>
        /// Size of each read from the filter.
        /// </summary>
        internal const int ReadSize = 65536;

        /// <summary>
        /// How the run ended; <see cref="RequestBodyFilterOutcomeEnum.None"/> while it runs.
        /// </summary>
        internal RequestBodyFilterOutcomeEnum Outcome => (RequestBodyFilterOutcomeEnum)Volatile.Read(ref _Outcome);

        /// <summary>
        /// True when the filter rejected or failed (the body must not be completed or retried).
        /// </summary>
        internal bool Failed => Outcome == RequestBodyFilterOutcomeEnum.Reject || Outcome == RequestBodyFilterOutcomeEnum.Error;

        /// <summary>
        /// The <c>reason</c> label of a filter error (<see cref="HookTelemetry.Reason"/>), or null.
        /// </summary>
        internal string? ErrorReason { get; private set; } = null;

        /// <summary>
        /// The rejection the filter threw: valid when <see cref="Outcome"/> is <see cref="RequestBodyFilterOutcomeEnum.Reject"/>,
        /// invalid when it is <see cref="RequestBodyFilterOutcomeEnum.Error"/> with reason <c>invalid_response</c>; else null.
        /// </summary>
        internal GatewayRequestBodyRejectedException? Rejection { get; private set; } = null;

        /// <summary>
        /// The type name of the exception the filter threw (for the log), or null.
        /// </summary>
        internal string? ExceptionType { get; private set; } = null;

        /// <summary>
        /// Bytes of the client's body the filter read.
        /// </summary>
        internal long BytesIn => Interlocked.Read(ref _BytesIn);

        /// <summary>
        /// Bytes of the filter's output handed to the sink (written to the origin, or kept in memory).
        /// </summary>
        internal long BytesOut => Interlocked.Read(ref _BytesOut);

        /// <summary>
        /// True when the output passed <see cref="MaxOutputBytes"/>.
        /// </summary>
        internal bool OutputLimitExceeded { get; private set; } = false;

        /// <summary>
        /// Most output bytes (<c>Transform</c>); 0 or less is no limit.
        /// </summary>
        internal long MaxOutputBytes { get; set; } = 0;

        /// <summary>
        /// True when the run filters a body already in memory, before any origin is contacted.
        /// </summary>
        internal bool InMemory { get; set; } = false;

        #endregion

        #region Private-Members

        private readonly RequestBodyFilterPlan _Plan;
        private readonly HookBufferBudget _Budget;
        private readonly string? _EndpointId;
        private readonly ActivityContext _Parent;
        private readonly Func<RequestBodyFilterRun, GatewayRequestBodyContext> _BuildContext;
        private readonly List<HookBufferLease> _Leases = new List<HookBufferLease>();
        private readonly object _LeaseLock = new object();
        private int _Outcome = 0;
        private long _BytesIn = 0;
        private long _BytesOut = 0;
        private bool _Released = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="plan">The decision's filter plan.</param>
        /// <param name="budget">The instance's hook buffer budget.</param>
        /// <param name="endpointId">Endpoint identifier, for the span.</param>
        /// <param name="parent">Parent span context; default uses the current span.</param>
        /// <param name="buildContext">Builds the filter's context; its reservation delegate is <see cref="Reserve"/>.</param>
        internal RequestBodyFilterRun(RequestBodyFilterPlan plan, HookBufferBudget budget, string? endpointId, ActivityContext parent, Func<RequestBodyFilterRun, GatewayRequestBodyContext> buildContext)
        {
            _Plan = plan ?? throw new ArgumentNullException(nameof(plan));
            _Budget = budget ?? throw new ArgumentNullException(nameof(budget));
            _EndpointId = endpointId;
            _Parent = parent;
            _BuildContext = buildContext ?? throw new ArgumentNullException(nameof(buildContext));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Reserve bytes for the filter from the hook buffer budget (<see cref="GatewayRequestBodyContext.TryReserveBuffer"/>).
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>The lease, or null when refused.</returns>
        internal IDisposable? Reserve(long bytes)
        {
            HookBufferLease lease = _Budget.Lease(HookBufferTelemetry.Kind.RequestFilter);
            if (!lease.TryResize(bytes)) return null;
            lock (_LeaseLock)
            {
                if (_Released)
                {
                    lease.Dispose();
                    return null;
                }
                _Leases.Add(lease);
            }
            return lease;
        }

        /// <summary>
        /// Start a lease of the hook buffer budget owned by this run (released with the run's leases).
        /// </summary>
        /// <returns>The lease, or null once the run's leases were released.</returns>
        internal HookBufferLease? OwnLease()
        {
            HookBufferLease lease = _Budget.Lease(HookBufferTelemetry.Kind.RequestFilter);
            lock (_LeaseLock)
            {
                if (_Released) return null;
                _Leases.Add(lease);
            }
            return lease;
        }

        /// <summary>
        /// Release every reservation the run and its filter hold. Idempotent; called when the run ends and again when the
        /// request ends.
        /// </summary>
        internal void ReleaseLeases()
        {
            List<HookBufferLease> leases;
            lock (_LeaseLock)
            {
                _Released = true;
                leases = new List<HookBufferLease>(_Leases);
                _Leases.Clear();
            }
            foreach (HookBufferLease lease in leases) lease.Dispose();
        }

        /// <summary>
        /// Run the filter over <paramref name="input"/> and hand its output to <paramref name="sink"/> read by read, until the
        /// filter ends the body. On success returns normally; otherwise throws: the input's own exception (as thrown) when
        /// the client's body failed, <see cref="RequestBodyTooLargeException"/> when the output passed
        /// <see cref="MaxOutputBytes"/>, the sink's exception when the sink failed, an <see cref="OperationCanceledException"/>
        /// on cancellation, and <see cref="RequestBodyFilterException"/> when the filter rejected or failed (see
        /// <see cref="Outcome"/>). Records telemetry once.
        /// </summary>
        /// <param name="input">The client's body.</param>
        /// <param name="sink">Takes each piece of output; must copy it before returning.</param>
        /// <param name="keepLeases">True to keep the run's reservations after a successful run (output kept in memory).</param>
        /// <param name="token">Cancellation token, handed to the filter's reads.</param>
        internal async Task RunAsync(RequestBodyFilterInput input, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> sink, bool keepLeases, CancellationToken token)
        {
            Activity? activity = HookTelemetry.Start(HookTelemetry.HookName.RequestBody, _EndpointId, _Parent);
            long started = Stopwatch.GetTimestamp();
            long sinkTicks = 0;
            Stream? filtered = null;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadSize);
            bool succeeded = false;
            try
            {
                try
                {
                    filtered = _Plan.Filter(_BuildContext(this), input);
                }
                catch (Exception e)
                {
                    if (input.Failure != null) Finish(RequestBodyFilterOutcomeEnum.Cancelled, null, null);
                    else Finish(RequestBodyFilterOutcomeEnum.Error, HookTelemetry.Reason.Exception, e.GetType().Name);
                    input.Failure?.Throw();
                    throw new RequestBodyFilterException();
                }
                if (filtered == null)
                {
                    Finish(RequestBodyFilterOutcomeEnum.Error, HookTelemetry.Reason.Exception, "null");
                    throw new RequestBodyFilterException();
                }

                while (true)
                {
                    int read;
                    try
                    {
                        read = await filtered.ReadAsync(buffer.AsMemory(0, ReadSize), token).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        Classify(e, input, token);
                        throw;
                    }
                    Interlocked.Exchange(ref _BytesIn, input.BytesRead);

                    if (read <= 0)
                    {
                        // A filter that swallowed a failure of the client's body does not turn it into a clean end.
                        if (input.Failure != null)
                        {
                            Finish(RequestBodyFilterOutcomeEnum.Cancelled, null, null);
                            input.Failure.Throw();
                        }

                        if (_Plan.Mode == GatewayRequestBodyFilterModeEnum.Inspect)
                        {
                            // Inspect returns every byte it read: the client's body must be at its end, and the counts equal.
                            if (!input.Ended)
                            {
                                int extra;
                                try
                                {
                                    extra = await input.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false);
                                }
                                catch (Exception)
                                {
                                    Finish(RequestBodyFilterOutcomeEnum.Cancelled, null, null);
                                    throw;
                                }
                                Interlocked.Exchange(ref _BytesIn, input.BytesRead);
                                if (extra > 0) FailLength();
                            }
                            if (BytesOut != input.BytesRead) FailLength();
                        }

                        break;
                    }

                    long total = Interlocked.Add(ref _BytesOut, read);
                    if (_Plan.Mode == GatewayRequestBodyFilterModeEnum.Inspect && total > input.BytesRead)
                    {
                        // More than it read: never hand those bytes on.
                        Interlocked.Add(ref _BytesOut, -read);
                        FailLength();
                    }
                    if (MaxOutputBytes > 0 && total > MaxOutputBytes)
                    {
                        Interlocked.Add(ref _BytesOut, -read);
                        OutputLimitExceeded = true;
                        Finish(RequestBodyFilterOutcomeEnum.Cancelled, null, null);
                        throw new RequestBodyTooLargeException(MaxOutputBytes, total);
                    }

                    long sinkStarted = Stopwatch.GetTimestamp();
                    try
                    {
                        await sink(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        Interlocked.Add(ref _BytesOut, -read);
                        Finish(RequestBodyFilterOutcomeEnum.Cancelled, null, null);
                        throw;
                    }
                    finally
                    {
                        sinkTicks += Stopwatch.GetTimestamp() - sinkStarted;
                    }
                }

                Finish(RequestBodyFilterOutcomeEnum.Pass, null, null);
                succeeded = true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                if (filtered != null)
                {
                    try
                    {
                        await filtered.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // A filter that fails to dispose changes nothing about the body.
                    }
                }
                if (!succeeded || !keepLeases) ReleaseLeases();

                // The filter's own time: everything but waiting for the client's body and for the sink.
                long ticks = Stopwatch.GetTimestamp() - started - input.WaitTicks - sinkTicks;
                double seconds = Math.Max(0, ticks) / (double)Stopwatch.Frequency;
                RequestBodyFilterOutcomeEnum outcome = Outcome == RequestBodyFilterOutcomeEnum.None ? RequestBodyFilterOutcomeEnum.Cancelled : Outcome;
                if (activity != null)
                {
                    activity.SetTag("switchboard.request_body.mode", _Plan.Mode.ToString());
                    activity.SetTag("switchboard.request_body.bytes_in", BytesIn);
                    activity.SetTag("switchboard.request_body.bytes_out", BytesOut);
                    activity.SetTag("switchboard.request_body.outcome", OutcomeLabel(outcome));
                }
                HookTelemetry.End(activity, HookTelemetry.HookName.RequestBody, OutcomeLabel(outcome), seconds, outcome == RequestBodyFilterOutcomeEnum.Error ? ErrorReason : null);
            }
        }

        /// <summary>
        /// Mark the run failed with a timeout (a body in memory whose filter did not finish within the hook timeout).
        /// </summary>
        internal void MarkTimeout()
        {
            Finish(RequestBodyFilterOutcomeEnum.Error, HookTelemetry.Reason.Timeout, null);
        }

        /// <summary>
        /// The <c>outcome</c> label of an outcome.
        /// </summary>
        internal static string OutcomeLabel(RequestBodyFilterOutcomeEnum outcome)
        {
            switch (outcome)
            {
                case RequestBodyFilterOutcomeEnum.Pass: return HookTelemetry.Outcome.Pass;
                case RequestBodyFilterOutcomeEnum.Reject: return HookTelemetry.Outcome.Reject;
                case RequestBodyFilterOutcomeEnum.Error: return HookTelemetry.Outcome.Error;
                default: return HookTelemetry.Outcome.Cancelled;
            }
        }

        #endregion

        #region Private-Methods

        // Sort an exception from a read of the filter: the client's body (recorded by the input), a cancellation, a
        // rejection, or a filter error. Throws RequestBodyFilterException for the filter's own failures; returns (so the
        // caller rethrows) otherwise.
        private void Classify(Exception e, RequestBodyFilterInput input, CancellationToken token)
        {
            if (input.Failure != null)
            {
                Finish(RequestBodyFilterOutcomeEnum.Cancelled, null, null);
                input.Failure.Throw();
            }
            if (e is OperationCanceledException && token.IsCancellationRequested)
            {
                Finish(RequestBodyFilterOutcomeEnum.Cancelled, null, null);
                return;
            }
            if (e is GatewayRequestBodyRejectedException rejection)
            {
                // A rejection whose response breaks the Respond rules is a filter error (invalid_response).
                Rejection = rejection;
                if (rejection.Validate().Count > 0) Finish(RequestBodyFilterOutcomeEnum.Error, HookTelemetry.Reason.InvalidResponse, e.GetType().Name);
                else Finish(RequestBodyFilterOutcomeEnum.Reject, null, null);
                throw new RequestBodyFilterException();
            }
            Finish(RequestBodyFilterOutcomeEnum.Error, HookTelemetry.Reason.Exception, e.GetType().Name);
            throw new RequestBodyFilterException();
        }

        private void FailLength()
        {
            Finish(RequestBodyFilterOutcomeEnum.Error, HookTelemetry.Reason.InvalidLength, null);
            throw new RequestBodyFilterException();
        }

        private void Finish(RequestBodyFilterOutcomeEnum outcome, string? reason, string? exceptionType)
        {
            if (Interlocked.CompareExchange(ref _Outcome, (int)outcome, (int)RequestBodyFilterOutcomeEnum.None) != (int)RequestBodyFilterOutcomeEnum.None) return;
            ErrorReason = reason;
            ExceptionType = exceptionType;
        }

        #endregion
    }
}
