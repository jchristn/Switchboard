namespace Test.Benchmark.Load
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Stub;

    /// <summary>
    /// Idle TCP echo connections per target, for the open-loop TCP load: a send takes an idle connection or opens a new
    /// one (connection setup then counts in that send's latency, as with a pooled HTTP client), and gives it back after
    /// a successful round trip. Thread safe.
    /// </summary>
    public sealed class TcpConnectionPool : IDisposable
    {
        #region Private-Members

        private readonly IReadOnlyList<TcpLoadTarget> _Targets;
        private readonly ConcurrentBag<TcpStubConnection>[] _Idle;
        private readonly CancellationToken _Token;
        private static readonly byte[] _EchoCommand = TcpStubProtocol.Command(TcpStubProtocol.CommandEcho);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create an empty pool.
        /// </summary>
        /// <param name="targets">Targets. Must not be empty.</param>
        /// <param name="token">Cancellation token for every connection (Ctrl+C).</param>
        /// <exception cref="ArgumentException">Thrown when <paramref name="targets"/> is null or empty.</exception>
        public TcpConnectionPool(IReadOnlyList<TcpLoadTarget> targets, CancellationToken token)
        {
            if (targets == null || targets.Count == 0) throw new ArgumentException("At least one target is required.", nameof(targets));
            _Targets = targets;
            _Token = token;
            _Idle = new ConcurrentBag<TcpStubConnection>[targets.Count];
            for (int i = 0; i < targets.Count; i++) _Idle[i] = new ConcurrentBag<TcpStubConnection>();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Take an idle connection to a target in <c>ECHO</c> mode, or open one.
        /// </summary>
        /// <param name="targetIndex">Target index.</param>
        /// <returns>The connection; check <see cref="TcpStubConnection.Error"/> (failed connections are disposed by the
        /// caller). Never null.</returns>
        public async Task<TcpStubConnection> RentAsync(int targetIndex)
        {
            if (_Idle[targetIndex].TryTake(out TcpStubConnection? idle)) return idle;
            return await OpenEchoAsync(_Targets[targetIndex], _Token).ConfigureAwait(false);
        }

        /// <summary>
        /// Give a healthy connection back.
        /// </summary>
        /// <param name="targetIndex">Target index.</param>
        /// <param name="connection">Connection.</param>
        public void Return(int targetIndex, TcpStubConnection connection)
        {
            if (connection.Error == null) _Idle[targetIndex].Add(connection);
            else connection.Dispose();
        }

        /// <summary>
        /// Open a connection to a target, check the greeting's group, and put it in <c>ECHO</c> mode.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="token">Cancellation token for the connection's life.</param>
        /// <returns>The connection; check <see cref="TcpStubConnection.Error"/> (<c>misroute</c> when another group
        /// greeted). Never null.</returns>
        public static async Task<TcpStubConnection> OpenEchoAsync(TcpLoadTarget target, CancellationToken token)
        {
            TcpStubConnection c = await TcpStubConnection.OpenAsync(target.Endpoint, target.ProxyV2ListenerId, TcpStubConnection.DefaultTimeoutMs, token).ConfigureAwait(false);
            if (c.Error != null) return c;
            await c.GuardAsync(TcpStubConnection.DefaultTimeoutMs, async (CancellationToken t) =>
            {
                if (!String.Equals(c.Greeting!.GroupId, target.ExpectedGroup, StringComparison.Ordinal)) return "misroute";
                await c.Stream!.WriteAsync(_EchoCommand, t).ConfigureAwait(false);
                return null;
            }).ConfigureAwait(false);
            return c;
        }

        /// <summary>
        /// Close every idle connection.
        /// </summary>
        public void Dispose()
        {
            foreach (ConcurrentBag<TcpStubConnection> bag in _Idle)
            {
                while (bag.TryTake(out TcpStubConnection? c)) c.Dispose();
            }
        }

        #endregion
    }
}
