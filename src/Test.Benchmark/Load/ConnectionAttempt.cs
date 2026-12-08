namespace Test.Benchmark.Load
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// One new connection: TCP connect, then an <see cref="IConnectionExchange"/>. Dispose closes the connection when it
    /// was kept open.
    /// </summary>
    public sealed class ConnectionAttempt : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// TCP connect time in milliseconds.
        /// </summary>
        public double ConnectMs { get; private set; } = 0;

        /// <summary>
        /// Connect plus exchange in milliseconds.
        /// </summary>
        public double TotalMs { get; private set; } = 0;

        /// <summary>
        /// Null on success, else the failure kind.
        /// </summary>
        public string? Error { get; private set; } = null;

        #endregion

        #region Private-Members

        private Stream? _Kept = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Open a connection and run the exchange.
        /// </summary>
        /// <param name="endpoint">Where to connect.</param>
        /// <param name="exchange">Exchange to run.</param>
        /// <param name="keepOpen">True to keep the connection open after the exchange (dispose the attempt to close it).</param>
        /// <param name="timeoutMs">Timeout for connect and exchange.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The attempt. Never null.</returns>
        public static async Task<ConnectionAttempt> RunAsync(IPEndPoint endpoint, IConnectionExchange exchange, bool keepOpen, int timeoutMs, CancellationToken token)
        {
            ConnectionAttempt attempt = new ConnectionAttempt();
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            NetworkStream? stream = null;
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(timeoutMs);
                long start = Stopwatch.GetTimestamp();
                try
                {
                    await socket.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
                    attempt.ConnectMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    stream = new NetworkStream(socket, true);
                    attempt.Error = await exchange.ExchangeAsync(stream, keepOpen, timeout.Token).ConfigureAwait(false);
                    attempt.TotalMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

                    // Let the server close first (Connection: close), so TIME_WAIT lands on the server side and a
                    // long run does not exhaust the client's ephemeral ports.
                    if (!keepOpen && attempt.Error == null)
                    {
                        byte[] scratch = new byte[1024];
                        while (await stream.ReadAsync(scratch, timeout.Token).ConfigureAwait(false) > 0)
                        {
                        }
                    }
                }
                catch (SocketException e)
                {
                    attempt.Error = "socket-" + e.SocketErrorCode;
                }
                catch (IOException)
                {
                    attempt.Error = "io";
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    attempt.Error = "timeout";
                }
            }

            if (keepOpen && attempt.Error == null && stream != null)
            {
                attempt._Kept = stream;
            }
            else
            {
                if (stream != null) stream.Dispose();
                else socket.Dispose();
            }
            return attempt;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Kept?.Dispose();
            _Kept = null;
        }

        #endregion
    }
}
