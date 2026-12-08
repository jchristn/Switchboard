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
    /// Closed loop: N workers, each sending its next request when the previous one completes. Good for the throughput
    /// ceiling; hides stalls (coordinated omission), so latency claims use <see cref="OpenLoopDriver"/>.
    /// </summary>
    public static class ClosedLoopDriver
    {
        #region Public-Methods

        /// <summary>
        /// Run one timed window. Workers stop starting requests at the deadline and let in-flight ones finish; the
        /// measured duration runs to the end of that drain.
        /// </summary>
        /// <param name="client">Pooled HTTP client.</param>
        /// <param name="targets">Targets, used round robin. Must not be empty.</param>
        /// <param name="concurrency">Workers. Minimum 1.</param>
        /// <param name="seconds">Window length in seconds.</param>
        /// <param name="recorder">Recorder for the window.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Measured duration in seconds.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="targets"/> is empty.</exception>
        public static async Task<double> RunAsync(HttpClient client, IReadOnlyList<LoadTarget> targets, int concurrency, double seconds, LatencyRecorder recorder, CancellationToken token)
        {
            if (targets == null || targets.Count == 0) throw new ArgumentException("At least one target is required.", nameof(targets));
            long next = -1;
            Stopwatch window = Stopwatch.StartNew();
            TimeSpan deadline = TimeSpan.FromSeconds(seconds);

            List<Task> workers = new List<Task>();
            for (int w = 0; w < Math.Max(1, concurrency); w++)
            {
                workers.Add(Task.Run(async () =>
                {
                    while (window.Elapsed < deadline && !token.IsCancellationRequested)
                    {
                        long i = Interlocked.Increment(ref next);
                        LoadTarget target = targets[(int)(i % targets.Count)];
                        long start = Stopwatch.GetTimestamp();
                        LoadResponse response = await LoadRequest.ExecuteAsync(client, target, token).ConfigureAwait(false);
                        if (response.Error == null) recorder.Success(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        else recorder.Failure(response.Error);
                    }
                }, token));
            }

            await Task.WhenAll(workers).ConfigureAwait(false);
            return window.Elapsed.TotalSeconds;
        }

        #endregion
    }
}
