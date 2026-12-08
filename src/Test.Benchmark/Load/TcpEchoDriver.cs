namespace Test.Benchmark.Load
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Metrics;
    using Test.Benchmark.Stub;

    /// <summary>
    /// TCP echo load: one operation is a round trip of <c>size</c> seeded bytes on an open connection in <c>ECHO</c>
    /// mode, checked byte for byte. Closed loop keeps one connection per worker; open loop draws from a
    /// <see cref="TcpConnectionPool"/>. A failed round trip closes its connection and counts as an error; the next
    /// operation opens a new one.
    /// </summary>
    public static class TcpEchoDriver
    {
        #region Public-Methods

        /// <summary>
        /// Closed loop: N workers, each with its own connection (to target <c>w % targets</c>), sending the next round
        /// trip when the previous one completes. Workers stop at the deadline and finish the round trip in flight.
        /// </summary>
        /// <param name="targets">Targets. Must not be empty.</param>
        /// <param name="concurrency">Workers. Minimum 1.</param>
        /// <param name="seconds">Window length in seconds.</param>
        /// <param name="size">Bytes per round trip. Minimum 1.</param>
        /// <param name="recorder">Recorder for the window.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Measured duration in seconds.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="targets"/> is empty.</exception>
        public static async Task<double> RunClosedAsync(IReadOnlyList<TcpLoadTarget> targets, int concurrency, double seconds, int size, LatencyRecorder recorder,
            CancellationToken token)
        {
            if (targets == null || targets.Count == 0) throw new ArgumentException("At least one target is required.", nameof(targets));
            Stopwatch window = Stopwatch.StartNew();
            TimeSpan deadline = TimeSpan.FromSeconds(seconds);
            List<Task> workers = new List<Task>();
            for (int w = 0; w < Math.Max(1, concurrency); w++)
            {
                int worker = w;
                workers.Add(Task.Run(async () =>
                {
                    TcpLoadTarget target = targets[worker % targets.Count];
                    byte[] payload = PayloadGenerator.Generate(Math.Max(1, size), (ulong)worker + 1);
                    byte[] scratch = new byte[payload.Length];
                    TcpStubConnection? connection = null;
                    try
                    {
                        while (window.Elapsed < deadline && !token.IsCancellationRequested)
                        {
                            if (connection == null)
                            {
                                connection = await TcpConnectionPool.OpenEchoAsync(target, token).ConfigureAwait(false);
                                if (connection.Error != null)
                                {
                                    recorder.Failure("connect-" + connection.Error);
                                    connection.Dispose();
                                    connection = null;
                                    await Task.Delay(10, token).ConfigureAwait(false);
                                    continue;
                                }
                            }

                            long start = Stopwatch.GetTimestamp();
                            string? error = await connection.RoundTripAsync(payload, scratch, TcpStubConnection.DefaultTimeoutMs).ConfigureAwait(false);
                            if (error == null)
                            {
                                recorder.Success(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                            }
                            else
                            {
                                recorder.Failure(error);
                                connection.Dispose();
                                connection = null;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                    }
                    finally
                    {
                        connection?.Dispose();
                    }
                }, CancellationToken.None));
            }

            await Task.WhenAll(workers).ConfigureAwait(false);
            return window.Elapsed.TotalSeconds;
        }

        /// <summary>
        /// Open loop: round trips at a fixed arrival rate, spread round robin over the targets, latency from the
        /// scheduled send (<see cref="OpenLoopDriver"/>).
        /// </summary>
        /// <param name="pool">Connection pool over the targets.</param>
        /// <param name="targetCount">Number of targets in the pool. Minimum 1.</param>
        /// <param name="ratePerSecond">Arrival rate. Minimum 1.</param>
        /// <param name="seconds">Window length in seconds.</param>
        /// <param name="size">Bytes per round trip. Minimum 1.</param>
        /// <param name="maxOutstanding">Most round trips in flight. Minimum 1.</param>
        /// <param name="recorder">Recorder for the window.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Measured duration in seconds.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="pool"/> is null.</exception>
        public static Task<double> RunOpenAsync(TcpConnectionPool pool, int targetCount, int ratePerSecond, double seconds, int size, int maxOutstanding,
            LatencyRecorder recorder, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(pool);
            byte[] payload = PayloadGenerator.Generate(Math.Max(1, size), 1);
            return OpenLoopDriver.RunAsync(async (long i) =>
            {
                int target = (int)(i % Math.Max(1, targetCount));
                TcpStubConnection connection = await pool.RentAsync(target).ConfigureAwait(false);
                if (connection.Error != null)
                {
                    string kind = "connect-" + connection.Error;
                    connection.Dispose();
                    return kind;
                }
                byte[] scratch = new byte[payload.Length];
                string? error = await connection.RoundTripAsync(payload, scratch, TcpStubConnection.DefaultTimeoutMs).ConfigureAwait(false);
                pool.Return(target, connection);
                return error;
            }, ratePerSecond, seconds, maxOutstanding, recorder, token);
        }

        #endregion
    }
}
