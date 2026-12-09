namespace Test.Benchmark.Load
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net.WebSockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Metrics;
    using Test.Benchmark.Stub;

    /// <summary>
    /// Closed-loop WebSocket message round trips (<c>load --protocol websocket</c>): each worker holds one connection to a
    /// target and sends a seeded binary message of the given size, waits for the stub's echo, and checks it byte for
    /// byte. Opening a connection is not timed; a failed round trip is counted and the worker reconnects.
    /// </summary>
    public static class WebSocketEchoDriver
    {
        #region Public-Members

        /// <summary>
        /// Milliseconds allowed for one upgrade or one round trip.
        /// </summary>
        public const int TimeoutMs = 30000;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run closed-loop workers for a window.
        /// </summary>
        /// <param name="targets">Targets; worker <c>i</c> uses target <c>i % count</c>.</param>
        /// <param name="concurrency">Workers (one connection each).</param>
        /// <param name="seconds">Window length.</param>
        /// <param name="size">Message bytes. Minimum 1.</param>
        /// <param name="recorder">Latency and error recorder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The measured duration in seconds.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="targets"/> is null or empty.</exception>
        public static async Task<double> RunClosedAsync(IReadOnlyList<WebSocketLoadTarget> targets, int concurrency, double seconds, int size, LatencyRecorder recorder,
            CancellationToken token)
        {
            if (targets == null || targets.Count == 0) throw new ArgumentException("At least one target is required.", nameof(targets));
            ArgumentNullException.ThrowIfNull(recorder);
            Stopwatch window = Stopwatch.StartNew();
            TimeSpan deadline = TimeSpan.FromSeconds(seconds);
            List<Task> workers = new List<Task>();
            for (int w = 0; w < Math.Max(1, concurrency); w++)
            {
                int worker = w;
                workers.Add(Task.Run(async () =>
                {
                    WebSocketLoadTarget target = targets[worker % targets.Count];
                    byte[] payload = PayloadGenerator.Generate(Math.Max(1, size), (ulong)worker + 1);
                    byte[] scratch = new byte[payload.Length + 1];
                    ClientWebSocket? socket = null;
                    try
                    {
                        while (window.Elapsed < deadline && !token.IsCancellationRequested)
                        {
                            if (socket == null)
                            {
                                socket = new ClientWebSocket();
                                string? openError = await OpenAsync(socket, target, token).ConfigureAwait(false);
                                if (openError != null)
                                {
                                    recorder.Failure("connect-" + openError);
                                    socket.Dispose();
                                    socket = null;
                                    await Task.Delay(10, token).ConfigureAwait(false);
                                    continue;
                                }
                            }

                            long start = Stopwatch.GetTimestamp();
                            string? error = await RoundTripAsync(socket!, payload, scratch, token).ConfigureAwait(false);
                            if (error == null)
                            {
                                recorder.Success(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                            }
                            else
                            {
                                recorder.Failure(error);
                                socket!.Dispose();
                                socket = null;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                    }
                    finally
                    {
                        if (socket != null) await CloseAsync(socket).ConfigureAwait(false);
                    }
                }, CancellationToken.None));
            }

            await Task.WhenAll(workers).ConfigureAwait(false);
            return window.Elapsed.TotalSeconds;
        }

        #endregion

        #region Private-Methods

        private static async Task<string?> OpenAsync(ClientWebSocket socket, WebSocketLoadTarget target, CancellationToken token)
        {
            socket.Options.CollectHttpResponseDetails = true;
            socket.Options.KeepAliveInterval = TimeSpan.Zero;
            try
            {
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cts.CancelAfter(TimeoutMs);
                    await socket.ConnectAsync(target.Url, cts.Token).ConfigureAwait(false);
                }
                string? group = null;
                if (socket.HttpResponseHeaders != null && socket.HttpResponseHeaders.TryGetValue(StubProtocol.StubGroupHeader, out IEnumerable<string>? values))
                    group = values.FirstOrDefault();
                if (!String.Equals(group, target.ExpectedGroup, StringComparison.Ordinal)) return "misroute";
                return null;
            }
            catch (WebSocketException e)
            {
                return "upgrade-" + e.WebSocketErrorCode;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return "timeout";
            }
        }

        private static async Task<string?> RoundTripAsync(ClientWebSocket socket, byte[] payload, byte[] scratch, CancellationToken token)
        {
            try
            {
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cts.CancelAfter(TimeoutMs);
                    await socket.SendAsync(payload, WebSocketMessageType.Binary, true, cts.Token).ConfigureAwait(false);
                    int length = 0;
                    while (true)
                    {
                        if (length >= scratch.Length) return "too-long";
                        ValueWebSocketReceiveResult result = await socket.ReceiveAsync(scratch.AsMemory(length), cts.Token).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close) return "closed";
                        length += result.Count;
                        if (result.EndOfMessage) break;
                    }
                    if (length != payload.Length) return "short-body";
                    if (!scratch.AsSpan(0, length).SequenceEqual(payload)) return "corrupt";
                    return null;
                }
            }
            catch (WebSocketException e)
            {
                return "ws-" + e.WebSocketErrorCode;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return "timeout";
            }
        }

        private static async Task CloseAsync(ClientWebSocket socket)
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    using (CancellationTokenSource cts = new CancellationTokenSource(2000))
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (WebSocketException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                socket.Dispose();
            }
        }

        #endregion
    }
}
