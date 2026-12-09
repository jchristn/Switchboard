#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using Switchboard.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The bounded queue and the one background consumer behind <see cref="SwitchboardCallbacks.RequestCompleted"/> and
    /// <see cref="SwitchboardCallbacks.TcpSessionCompleted"/> (plan item E6). Nothing is created until the first summary is
    /// queued, so a process with no completion callback has no queue and no consumer. A summary that cannot be queued (the
    /// queue is full, or the dispatcher was disposed) is dropped and counted on <c>switchboard_completion_dropped_total</c>,
    /// so every summary is either delivered or counted. A callback exception is logged with the request or connection ID
    /// and the exception type only, counted on <c>switchboard_hook_errors_total</c>, and never retried.
    /// <see cref="DrainAsync"/> waits for the queue to empty (graceful shutdown); <see cref="Dispose(TimeSpan)"/> stops
    /// taking summaries, waits up to the given time for the queued ones, and counts what is left as dropped. Thread-safe.
    /// </summary>
    internal sealed class CompletionDispatcher : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// Logging for callback exceptions; null logs nothing.
        /// </summary>
        internal LoggingModule? Logging
        {
            get => Volatile.Read(ref _Logging);
            set => Volatile.Write(ref _Logging, value);
        }

        /// <summary>
        /// Capacity of the queue, or 0 before the first summary created it.
        /// </summary>
        internal int Capacity => Volatile.Read(ref _Capacity);

        /// <summary>
        /// True once the queue and its consumer exist.
        /// </summary>
        internal bool Started => _Channel != null;

        /// <summary>
        /// Summaries queued and not yet handed to their callback (or counted as dropped).
        /// </summary>
        internal long Pending => Interlocked.Read(ref _Pending);

        /// <summary>
        /// Summaries handed to their callback, including those whose callback threw.
        /// </summary>
        internal long Delivered => Interlocked.Read(ref _Delivered);

        /// <summary>
        /// Callback invocations that threw.
        /// </summary>
        internal long Failed => Interlocked.Read(ref _Failed);

        /// <summary>
        /// Request summaries dropped.
        /// </summary>
        internal long DroppedRequests => Interlocked.Read(ref _DroppedRequests);

        /// <summary>
        /// TCP session summaries dropped.
        /// </summary>
        internal long DroppedTcpSessions => Interlocked.Read(ref _DroppedTcpSessions);

        #endregion

        #region Private-Members

        private const string _Header = "[CompletionDispatcher] ";
        private readonly object _StartLock = new object();
        private volatile Channel<CompletionWorkItem>? _Channel = null;
        private Task? _Consumer = null;
        private LoggingModule? _Logging = null;
        private int _Capacity = 0;
        private int _Disposed = 0;
        private int _Abandoned = 0;
        private long _Pending = 0;
        private long _Delivered = 0;
        private long _Failed = 0;
        private long _DroppedRequests = 0;
        private long _DroppedTcpSessions = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Creates no queue and no consumer.
        /// </summary>
        /// <param name="logging">Logging; may be null.</param>
        internal CompletionDispatcher(LoggingModule? logging = null)
        {
            _Logging = logging;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Queue a request summary for its callback, or count it as dropped. Never throws and never blocks.
        /// </summary>
        /// <param name="callback">Callback.</param>
        /// <param name="summary">Summary.</param>
        /// <param name="capacity">Queue capacity, used when this call creates the queue.</param>
        /// <returns>True when queued.</returns>
        internal bool Enqueue(Action<GatewayRequestSummary> callback, GatewayRequestSummary summary, int capacity)
        {
            return TryWrite(new CompletionWorkItem(callback, summary), capacity);
        }

        /// <summary>
        /// Queue a TCP session summary for its callback, or count it as dropped. Never throws and never blocks.
        /// </summary>
        /// <param name="callback">Callback.</param>
        /// <param name="summary">Summary.</param>
        /// <param name="capacity">Queue capacity, used when this call creates the queue.</param>
        /// <returns>True when queued.</returns>
        internal bool Enqueue(Action<TcpSessionSummary> callback, TcpSessionSummary summary, int capacity)
        {
            return TryWrite(new CompletionWorkItem(callback, summary), capacity);
        }

        /// <summary>
        /// Wait until every queued summary has been handed to its callback, or the timeout passes. Summaries queued
        /// meanwhile are waited for too. Returns at once when nothing was ever queued.
        /// </summary>
        /// <param name="timeout">Longest wait; zero or less checks once.</param>
        /// <param name="token">Cancellation token; cancelling ends the wait early (no exception).</param>
        /// <returns>True when the queue is empty.</returns>
        internal async Task<bool> DrainAsync(TimeSpan timeout, CancellationToken token = default)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (Interlocked.Read(ref _Pending) > 0)
            {
                if (sw.Elapsed >= timeout || token.IsCancellationRequested) return false;
                try
                {
                    await Task.Delay(10, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Stop taking summaries (later ones are counted as dropped), wait up to <paramref name="timeout"/> for the queued
        /// ones to be delivered, then count what is left as dropped. Only the first call does the work.
        /// </summary>
        /// <param name="timeout">Longest wait for the queue to empty.</param>
        internal void Dispose(TimeSpan timeout)
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;

            Channel<CompletionWorkItem>? channel;
            Task? consumer;
            lock (_StartLock)
            {
                channel = _Channel;
                consumer = _Consumer;
            }
            if (channel == null) return;

            channel.Writer.TryComplete();
            bool finished = false;
            try
            {
                finished = consumer == null || consumer.Wait(timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
            }
            catch (AggregateException)
            {
                finished = true;
            }

            if (!finished)
            {
                // A callback that never returns keeps the rest from being delivered: count them, so every summary is
                // delivered or counted.
                Volatile.Write(ref _Abandoned, 1);
                int left = 0;
                while (channel.Reader.TryRead(out CompletionWorkItem item))
                {
                    CountDropped(item.Kind);
                    Interlocked.Decrement(ref _Pending);
                    left++;
                }
                Logging?.Warn(_Header + "completion callbacks did not finish within " + (long)timeout.TotalMilliseconds + "ms at shutdown; " + left + " summaries were dropped");
            }
        }

        /// <summary>
        /// Stop taking summaries and stop without waiting; queued summaries are counted as dropped once the consumer sees
        /// them. Prefer <see cref="Dispose(TimeSpan)"/>.
        /// </summary>
        public void Dispose()
        {
            Dispose(TimeSpan.Zero);
        }

        #endregion

        #region Private-Methods

        private bool TryWrite(CompletionWorkItem item, int capacity)
        {
            try
            {
                if (Volatile.Read(ref _Disposed) == 0)
                {
                    Channel<CompletionWorkItem>? channel = _Channel ?? Start(capacity);
                    if (channel != null)
                    {
                        Interlocked.Increment(ref _Pending);
                        if (channel.Writer.TryWrite(item)) return true;
                        Interlocked.Decrement(ref _Pending);
                    }
                }
            }
            catch (Exception)
            {
                // Queueing never fails a request; the summary is counted as dropped below.
            }

            CountDropped(item.Kind);
            return false;
        }

        // Null once disposed: Dispose reads the channel under the same lock, so no queue is created after it looked.
        private Channel<CompletionWorkItem>? Start(int capacity)
        {
            lock (_StartLock)
            {
                if (_Channel != null) return _Channel;
                if (Volatile.Read(ref _Disposed) == 1) return null;
                int bounded = Math.Clamp(capacity, 100, 1000000);
                Channel<CompletionWorkItem> channel = Channel.CreateBounded<CompletionWorkItem>(new BoundedChannelOptions(bounded)
                {
                    FullMode = BoundedChannelFullMode.Wait,
                    SingleReader = false,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false
                });
                Volatile.Write(ref _Capacity, bounded);
                _Consumer = Task.Run(() => ConsumeAsync(channel.Reader));
                _Channel = channel;
                return channel;
            }
        }

        private async Task ConsumeAsync(ChannelReader<CompletionWorkItem> reader)
        {
            try
            {
                while (await reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    while (reader.TryRead(out CompletionWorkItem item))
                    {
                        if (Volatile.Read(ref _Abandoned) == 1) CountDropped(item.Kind);
                        else Deliver(item);
                        Interlocked.Decrement(ref _Pending);
                    }
                }
            }
            catch (Exception e)
            {
                Logging?.Warn(_Header + "completion consumer stopped: " + e.GetType().Name);
            }
        }

        private void Deliver(CompletionWorkItem item)
        {
            bool request = item.Request != null;
            string hook = request ? HookTelemetry.HookName.RequestCompleted : HookTelemetry.HookName.TcpSessionCompleted;
            long started = Stopwatch.GetTimestamp();
            Exception? failure = null;
            try
            {
                if (request) item.RequestCallback!(item.Request!);
                else item.TcpCallback!(item.TcpSession!);
            }
            catch (Exception e)
            {
                failure = e;
            }

            Interlocked.Increment(ref _Delivered);
            double seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
            if (failure == null)
            {
                HookTelemetry.End(null, hook, HookTelemetry.Outcome.Ok, seconds, null);
                return;
            }

            Interlocked.Increment(ref _Failed);
            HookTelemetry.End(null, hook, HookTelemetry.Outcome.Error, seconds, HookTelemetry.Reason.Exception);
            // D4 and D8: the ID and the exception type only; the message may carry what the callback saw.
            if (request)
                Logging?.Warn(_Header + "RequestCompleted callback threw " + failure.GetType().Name + " for request " + item.Request!.RequestId + "; the summary is not retried");
            else
                Logging?.Warn(_Header + "TcpSessionCompleted callback threw " + failure.GetType().Name + " for connection " + item.TcpSession!.ConnectionId + "; the summary is not retried");
        }

        private void CountDropped(string kind)
        {
            if (kind == HookTelemetry.CompletionKind.Request) Interlocked.Increment(ref _DroppedRequests);
            else Interlocked.Increment(ref _DroppedTcpSessions);
            HookTelemetry.RecordCompletionDropped(kind);
        }

        #endregion
    }
}
