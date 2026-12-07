#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Services;

    /// <summary>
    /// A stand-in for a TCP listener host: an <see cref="IListenerHost"/> whose bound state, active count, and endpoint
    /// count the test sets, and which records <see cref="StopAccepting"/> calls. <see cref="WaitForIdleAsync"/> waits
    /// until the test sets <see cref="Active"/> to 0.
    /// </summary>
    public sealed class FakeListenerHost : IListenerHost
    {
        private volatile bool _Bound;
        private int _Active;
        private int _StopCalls;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="listenerId">Listener identifier.</param>
        public FakeListenerHost(string listenerId)
        {
            ListenerId = listenerId ?? throw new ArgumentNullException(nameof(listenerId));
        }

        /// <inheritdoc />
        public string ListenerId { get; }

        /// <inheritdoc />
        public string Name => "fake listener host '" + ListenerId + "'";

        /// <summary>
        /// Value of <see cref="IsBound"/>.
        /// </summary>
        public bool Bound
        {
            get => _Bound;
            set => _Bound = value;
        }

        /// <summary>
        /// Value of <see cref="ActiveCount"/>.
        /// </summary>
        public int Active
        {
            get => Volatile.Read(ref _Active);
            set => Volatile.Write(ref _Active, value);
        }

        /// <summary>
        /// Value of <see cref="EndpointCount"/>.
        /// </summary>
        public int Endpoints { get; set; } = 0;

        /// <summary>
        /// How many times <see cref="StopAccepting"/> was called.
        /// </summary>
        public int StopCalls => Volatile.Read(ref _StopCalls);

        /// <inheritdoc />
        public bool IsBound => _Bound;

        /// <inheritdoc />
        public int ActiveCount => Active;

        /// <inheritdoc />
        public int EndpointCount => Endpoints;

        /// <inheritdoc />
        public void StopAccepting()
        {
            Interlocked.Increment(ref _StopCalls);
            _Bound = false;
        }

        /// <inheritdoc />
        public async Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken token = default)
        {
            DateTime deadline = DateTime.UtcNow.Add(timeout);
            while (Active > 0)
            {
                if (DateTime.UtcNow >= deadline) return false;
                await Task.Delay(20, token).ConfigureAwait(false);
            }
            return true;
        }
    }
}
