namespace Test.Benchmark.Sut
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Samples a process's resident memory on an interval and keeps the peak since the last <see cref="Reset"/>.
    /// Thread safe.
    /// </summary>
    public sealed class MemorySampler : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Peak resident bytes since the last reset.
        /// </summary>
        public long PeakBytes
        {
            get { return Interlocked.Read(ref _Peak); }
        }

        #endregion

        #region Private-Members

        private readonly Func<long> _Read;
        private readonly int _IntervalMs;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private Task? _Loop = null;
        private long _Peak = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a sampler.
        /// </summary>
        /// <param name="read">Returns the current resident bytes.</param>
        /// <param name="intervalMs">Sampling interval. Minimum 10.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="read"/> is null.</exception>
        public MemorySampler(Func<long> read, int intervalMs)
        {
            _Read = read ?? throw new ArgumentNullException(nameof(read));
            _IntervalMs = Math.Max(10, intervalMs);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start sampling. Idempotent.
        /// </summary>
        public void Start()
        {
            if (_Loop != null) return;
            _Loop = Task.Run(() => LoopAsync(_Cts.Token));
        }

        /// <summary>
        /// Reset the peak to the current value.
        /// </summary>
        /// <returns>The current resident bytes.</returns>
        public long Reset()
        {
            long now = _Read();
            Interlocked.Exchange(ref _Peak, now);
            return now;
        }

        /// <summary>
        /// Current resident bytes; also updates the peak.
        /// </summary>
        /// <returns>Bytes.</returns>
        public long Sample()
        {
            long now = _Read();
            Observe(now);
            return now;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            _Cts.Cancel();
            if (_Loop != null)
            {
                try
                {
                    await _Loop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                Observe(_Read());
                await Task.Delay(_IntervalMs, token).ConfigureAwait(false);
            }
        }

        private void Observe(long value)
        {
            long current = Interlocked.Read(ref _Peak);
            while (value > current)
            {
                long prior = Interlocked.CompareExchange(ref _Peak, value, current);
                if (prior == current) break;
                current = prior;
            }
        }

        #endregion
    }
}
