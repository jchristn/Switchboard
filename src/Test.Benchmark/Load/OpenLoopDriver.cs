namespace Test.Benchmark.Load
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Metrics;

    /// <summary>
    /// Open loop: requests are sent on a fixed schedule whether or not earlier ones have completed, and latency is
    /// measured from the scheduled send time, so a server stall shows up in the percentiles instead of slowing the
    /// sender (no coordinated omission). A send that would exceed the outstanding cap is counted as a failure
    /// (<c>dropped-outstanding-cap</c>).
    /// </summary>
    public static class OpenLoopDriver
    {
        #region Public-Methods

        /// <summary>
        /// Run one timed window at a fixed arrival rate, then wait for in-flight requests to finish.
        /// </summary>
        /// <param name="client">Pooled HTTP client.</param>
        /// <param name="targets">Targets, used round robin. Must not be empty.</param>
        /// <param name="ratePerSecond">Arrival rate. Minimum 1.</param>
        /// <param name="seconds">Window length in seconds.</param>
        /// <param name="maxOutstanding">Most requests in flight at once. Minimum 1.</param>
        /// <param name="recorder">Recorder for the window.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Measured duration in seconds (to the end of the drain).</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="targets"/> is empty.</exception>
        public static Task<double> RunAsync(HttpClient client, IReadOnlyList<LoadTarget> targets, int ratePerSecond, double seconds, int maxOutstanding,
            LatencyRecorder recorder, CancellationToken token)
        {
            if (targets == null || targets.Count == 0) throw new ArgumentException("At least one target is required.", nameof(targets));
            return RunAsync(async (long i) =>
            {
                LoadResponse response = await LoadRequest.ExecuteAsync(client, targets[(int)(i % targets.Count)], token).ConfigureAwait(false);
                return response.Error;
            }, ratePerSecond, seconds, maxOutstanding, recorder, token);
        }

        /// <summary>
        /// Run one timed window of any operation at a fixed arrival rate, then wait for in-flight operations to finish.
        /// Used by the HTTP overload and by the TCP echo load.
        /// </summary>
        /// <param name="operation">The operation for send number i (starting at 0): returns null on success, else the
        /// failure kind. Must not throw.</param>
        /// <param name="ratePerSecond">Arrival rate. Minimum 1.</param>
        /// <param name="seconds">Window length in seconds.</param>
        /// <param name="maxOutstanding">Most operations in flight at once. Minimum 1.</param>
        /// <param name="recorder">Recorder for the window.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Measured duration in seconds (to the end of the drain).</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="operation"/> is null.</exception>
        public static async Task<double> RunAsync(Func<long, Task<string?>> operation, int ratePerSecond, double seconds, int maxOutstanding,
            LatencyRecorder recorder, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(operation);
            double interval = (double)Stopwatch.Frequency / Math.Max(1, ratePerSecond);
            long windowTicks = (long)(seconds * Stopwatch.Frequency);
            long origin = Stopwatch.GetTimestamp();
            int outstanding = 0;

            // A dedicated thread keeps the schedule: it sleeps while the next send is more than 2 ms away and spins
            // for the last stretch, so sends leave close to their scheduled time instead of in timer-tick bursts. It
            // costs one core while the window runs.
            TaskCompletionSource<bool> done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread scheduler = new Thread(() =>
            {
                try
                {
                    long issued = 0;
                    while (!token.IsCancellationRequested)
                    {
                        long scheduled = origin + (long)(issued * interval);
                        if (scheduled - origin >= windowTicks) break;
                        WaitUntil(scheduled, token);

                        long index = issued;
                        issued++;
                        recorder.Sent();
                        if (Volatile.Read(ref outstanding) >= maxOutstanding)
                        {
                            recorder.Failure("dropped-outstanding-cap");
                            continue;
                        }

                        Interlocked.Increment(ref outstanding);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                string? error = await operation(index).ConfigureAwait(false);
                                if (error == null) recorder.Success(TicksToMs(Stopwatch.GetTimestamp() - scheduled));
                                else recorder.Failure(error);
                            }
                            finally
                            {
                                Interlocked.Decrement(ref outstanding);
                            }
                        }, CancellationToken.None);
                    }
                    done.TrySetResult(true);
                }
                catch (Exception e)
                {
                    done.TrySetException(e);
                }
            });
            scheduler.IsBackground = true;
            scheduler.Name = "open-loop-scheduler";
            scheduler.Priority = ThreadPriority.AboveNormal;
            scheduler.Start();
            await done.Task.ConfigureAwait(false);

            // Drain: let in-flight requests finish (bounded by the client timeout).
            while (Volatile.Read(ref outstanding) > 0 && !token.IsCancellationRequested)
                await Task.Delay(5, token).ConfigureAwait(false);

            return TicksToMs(Stopwatch.GetTimestamp() - origin) / 1000.0;
        }

        #endregion

        #region Private-Methods

        private static void WaitUntil(long timestamp, CancellationToken token)
        {
            long twoMs = Stopwatch.Frequency / 500;
            while (!token.IsCancellationRequested)
            {
                long remaining = timestamp - Stopwatch.GetTimestamp();
                if (remaining <= 0) return;
                if (remaining > twoMs) Thread.Sleep(1);
                else Thread.SpinWait(20);
            }
        }

        private static double TicksToMs(long ticks)
        {
            return ticks * 1000.0 / Stopwatch.Frequency;
        }

        #endregion
    }
}
