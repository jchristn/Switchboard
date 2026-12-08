namespace Test.Benchmark.Load
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Stub;

    /// <summary>
    /// A long-lived TCP connection in <c>ECHO</c> mode that pings itself (one small round trip every interval) and records
    /// when each ping succeeded and when, and how, the connection ended. Used by the drain scenario. The ping loop is the
    /// only writer; read the results after it has stopped.
    /// </summary>
    public sealed class HeldEchoConnection : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The connection. Never null.
        /// </summary>
        public TcpStubConnection Connection { get; }

        /// <summary>
        /// Origin that greeted the connection. Never null.
        /// </summary>
        public string OriginId { get; }

        /// <summary>
        /// Milliseconds on the scenario clock when a ping first failed (the connection ended); -1 while it works.
        /// </summary>
        public double ClosedAtMs { get; private set; } = -1;

        /// <summary>
        /// Failure kind of the ping that found the connection ended, or null.
        /// </summary>
        public string? CloseKind { get; private set; } = null;

        /// <summary>
        /// Scenario clock times of successful pings, milliseconds. Never null.
        /// </summary>
        public List<double> SuccessAtMs { get; } = new List<double>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Wrap an open connection in <c>ECHO</c> mode.
        /// </summary>
        /// <param name="connection">Connection, already greeted and in ECHO mode.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="connection"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the connection has no greeting.</exception>
        public HeldEchoConnection(TcpStubConnection connection)
        {
            Connection = connection ?? throw new ArgumentNullException(nameof(connection));
            if (connection.Greeting == null) throw new ArgumentException("The connection has no greeting.", nameof(connection));
            OriginId = connection.Greeting.OriginId;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Ping until the connection ends or <paramref name="stop"/> is cancelled.
        /// </summary>
        /// <param name="clock">Scenario clock.</param>
        /// <param name="intervalMs">Milliseconds between pings. Minimum 1.</param>
        /// <param name="stop">Stops the loop.</param>
        /// <returns>Task.</returns>
        public async Task PingAsync(Stopwatch clock, int intervalMs, CancellationToken stop)
        {
            byte[] payload = PayloadGenerator.Generate(16, (ulong)OriginId.Length + 3);
            byte[] scratch = new byte[payload.Length];
            while (!stop.IsCancellationRequested)
            {
                string? error = await Connection.RoundTripAsync(payload, scratch, 10000).ConfigureAwait(false);
                if (error != null)
                {
                    ClosedAtMs = clock.Elapsed.TotalMilliseconds;
                    CloseKind = error;
                    return;
                }
                SuccessAtMs.Add(clock.Elapsed.TotalMilliseconds);
                try
                {
                    await Task.Delay(Math.Max(1, intervalMs), stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <summary>
        /// Close the connection.
        /// </summary>
        public void Dispose()
        {
            Connection.Dispose();
        }

        #endregion
    }
}
