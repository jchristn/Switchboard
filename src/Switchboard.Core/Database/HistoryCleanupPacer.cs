#nullable enable

namespace Switchboard.Core.Database
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Paces a history cleanup (request, TCP session, or management history) so it yields to the history writers,
    /// which share the database (and, on SQLite, the one connection). A cleanup deletes in statements of a few
    /// rows each, oldest first, each its own transaction; the pacer chooses how many rows each statement deletes and
    /// how long to wait after it:
    /// <list type="bullet">
    /// <item>Time-budgeted chunks: the first statement deletes <see cref="InitialChunkSize"/> rows; the next size is
    /// the measured rate times <see cref="TargetChunkTime"/>, at most double and at least half the previous size,
    /// within <see cref="MinChunkSize"/> and <see cref="MaxChunkSize"/>. The size learned carries over to later runs.</item>
    /// <item>Duty cycle: after each statement the cleanup waits <see cref="PauseFactor"/> times as long as the
    /// statement took, and at least <see cref="MinPause"/>, so the writers get the database most of the time.</item>
    /// <item>Writer pressure: before each statement, while <see cref="PressureSource"/> reports a writer queue more
    /// than <see cref="PressureThreshold"/> full, the cleanup waits (polling every <see cref="PressurePollInterval"/>)
    /// and halves the chunk size once per wait. After <see cref="MaxPressureWait"/> of waiting it deletes one chunk
    /// of <see cref="MinChunkSize"/> rows anyway, so a writer that cannot keep up even without the cleanup does not
    /// stop the cleanup for good.</item>
    /// </list>
    /// A large backlog therefore takes longer to trim, by design: the writers come first. Runs on one pacer take turns
    /// (one waits for the other), so cleanups that share a pacer never hold the database together; the learned chunk
    /// size and the counters carry over between them. Settings may be changed at any time. Thread-safe.
    /// </summary>
    public class HistoryCleanupPacer
    {
        #region Public-Members

        /// <summary>
        /// Rows the first statement deletes, before any time is measured. Default 200. Clamped to 1 or more.
        /// </summary>
        public int InitialChunkSize
        {
            get => _InitialChunkSize;
            set
            {
                _InitialChunkSize = value < 1 ? 1 : value;
                lock (_Lock)
                {
                    _ChunkSize = Clamp(_InitialChunkSize);
                }
            }
        }

        /// <summary>
        /// Fewest rows one statement deletes. Default 50. Clamped to 1 or more.
        /// </summary>
        public int MinChunkSize
        {
            get => _MinChunkSize;
            set => _MinChunkSize = value < 1 ? 1 : value;
        }

        /// <summary>
        /// Most rows one statement deletes. Default 5000. Clamped to 1 or more.
        /// </summary>
        public int MaxChunkSize
        {
            get => _MaxChunkSize;
            set => _MaxChunkSize = value < 1 ? 1 : value;
        }

        /// <summary>
        /// Time one statement should take; the chunk size follows the measured rate toward it. Default 75 ms. Clamped
        /// to 1 ms or more.
        /// </summary>
        public TimeSpan TargetChunkTime
        {
            get => _TargetChunkTime;
            set => _TargetChunkTime = value < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : value;
        }

        /// <summary>
        /// Wait after each statement, as a multiple of the time the statement took. Default 2, so the cleanup holds
        /// the database at most a third of the time. Clamped to 0 or more.
        /// </summary>
        public double PauseFactor
        {
            get => _PauseFactor;
            set => _PauseFactor = value < 0 || Double.IsNaN(value) ? 0 : value;
        }

        /// <summary>
        /// Shortest wait after each statement. Default 50 ms. Clamped to zero or more.
        /// </summary>
        public TimeSpan MinPause
        {
            get => _MinPause;
            set => _MinPause = value < TimeSpan.Zero ? TimeSpan.Zero : value;
        }

        /// <summary>
        /// Fill of the fullest history writer queue (0 to 1, records queued over queue capacity), read before every
        /// statement; null means no writer to yield to.
        /// </summary>
        public Func<double>? PressureSource { get; set; } = null;

        /// <summary>
        /// Queue fill above which the cleanup waits for the writers. Default 0.25. Clamped to 0 to 1.
        /// </summary>
        public double PressureThreshold
        {
            get => _PressureThreshold;
            set => _PressureThreshold = value < 0 || Double.IsNaN(value) ? 0 : (value > 1 ? 1 : value);
        }

        /// <summary>
        /// How often the queue fill is read again while the cleanup waits for the writers. Default 100 ms. Clamped to
        /// 1 ms or more.
        /// </summary>
        public TimeSpan PressurePollInterval
        {
            get => _PressurePollInterval;
            set => _PressurePollInterval = value < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : value;
        }

        /// <summary>
        /// Longest wait for the writers before one statement of <see cref="MinChunkSize"/> rows runs anyway. Default
        /// 10 seconds. Clamped to zero or more.
        /// </summary>
        public TimeSpan MaxPressureWait
        {
            get => _MaxPressureWait;
            set => _MaxPressureWait = value < TimeSpan.Zero ? TimeSpan.Zero : value;
        }

        /// <summary>
        /// Function returning the current UTC time, used to time statements and waits. Default <see cref="DateTime.UtcNow"/>.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null.</exception>
        public Func<DateTime> Clock
        {
            get => _Clock;
            set => _Clock = value ?? throw new ArgumentNullException(nameof(Clock));
        }

        /// <summary>
        /// Function that waits, used for the pauses. Default <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null.</exception>
        public Func<TimeSpan, CancellationToken, Task> Delay
        {
            get => _Delay;
            set => _Delay = value ?? throw new ArgumentNullException(nameof(Delay));
        }

        /// <summary>
        /// Rows the next statement deletes (the learned chunk size).
        /// </summary>
        public int ChunkSize
        {
            get
            {
                lock (_Lock)
                {
                    return Clamp(_ChunkSize);
                }
            }
        }

        /// <summary>
        /// Delete statements run since this pacer was created.
        /// </summary>
        public long Statements
        {
            get => Interlocked.Read(ref _Statements);
        }

        /// <summary>
        /// Total time, since this pacer was created, the cleanup spent waiting because a writer queue was over
        /// <see cref="PressureThreshold"/>.
        /// </summary>
        public TimeSpan PressureWaitTime
        {
            get => TimeSpan.FromTicks(Interlocked.Read(ref _PressureWaitTicks));
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly SemaphoreSlim _RunGate = new SemaphoreSlim(1, 1);
        private int _InitialChunkSize = 200;
        private int _MinChunkSize = 50;
        private int _MaxChunkSize = 5000;
        private int _ChunkSize = 200;
        private TimeSpan _TargetChunkTime = TimeSpan.FromMilliseconds(75);
        private double _PauseFactor = 2;
        private TimeSpan _MinPause = TimeSpan.FromMilliseconds(50);
        private double _PressureThreshold = 0.25;
        private TimeSpan _PressurePollInterval = TimeSpan.FromMilliseconds(100);
        private TimeSpan _MaxPressureWait = TimeSpan.FromSeconds(10);
        private Func<DateTime> _Clock = () => DateTime.UtcNow;
        private Func<TimeSpan, CancellationToken, Task> _Delay = (delay, token) => Task.Delay(delay, token);
        private long _Statements = 0;
        private long _PressureWaitTicks = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        public HistoryCleanupPacer()
        {
        }

        /// <summary>
        /// A pacer that deletes exactly <paramref name="chunkSize"/> rows per statement with no pause and no writer
        /// to yield to (tests and one-off deletes).
        /// </summary>
        /// <param name="chunkSize">Rows per statement. Clamped to 1 or more.</param>
        /// <returns>Pacer.</returns>
        public static HistoryCleanupPacer Fixed(int chunkSize)
        {
            int size = chunkSize < 1 ? 1 : chunkSize;
            HistoryCleanupPacer pacer = new HistoryCleanupPacer();
            pacer.MinChunkSize = size;
            pacer.MaxChunkSize = size;
            pacer.InitialChunkSize = size;
            pacer.PauseFactor = 0;
            pacer.MinPause = TimeSpan.Zero;
            return pacer;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a chunked delete: call <paramref name="deleteChunk"/> with the chunk size until it deletes fewer rows
        /// than asked, waiting for the writers before each call and pausing after each one. A run on this pacer that is
        /// already in progress finishes first.
        /// </summary>
        /// <param name="deleteChunk">Deletes at most the given number of rows (oldest first) in one statement and
        /// returns how many it deleted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        /// <exception cref="ArgumentNullException">Thrown when deleteChunk is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        public async Task<int> RunAsync(Func<int, CancellationToken, Task<int>> deleteChunk, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(deleteChunk);

            await _RunGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await RunChunksAsync(deleteChunk, token).ConfigureAwait(false);
            }
            finally
            {
                _RunGate.Release();
            }
        }

        #endregion

        #region Private-Methods

        private async Task<int> RunChunksAsync(Func<int, CancellationToken, Task<int>> deleteChunk, CancellationToken token)
        {
            int total = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                bool forced = await WaitForWritersAsync(token).ConfigureAwait(false);
                int size = forced ? _MinChunkSize : ChunkSize;

                DateTime started = _Clock();
                int deleted = await deleteChunk(size, token).ConfigureAwait(false);
                TimeSpan elapsed = _Clock() - started;
                if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;

                Interlocked.Increment(ref _Statements);
                total += deleted;
                if (deleted < size) return total;

                Adapt(size, elapsed);
                TimeSpan pause = TimeSpan.FromTicks((long)(elapsed.Ticks * _PauseFactor));
                if (pause < _MinPause) pause = _MinPause;
                if (pause > TimeSpan.Zero) await _Delay(pause, token).ConfigureAwait(false);
            }
        }

        private int Clamp(int size)
        {
            int min = _MinChunkSize;
            int max = _MaxChunkSize < min ? min : _MaxChunkSize;
            if (size < min) return min;
            if (size > max) return max;
            return size;
        }

        // Next size: the measured rate times the target time, within half and double the size just used.
        private void Adapt(int size, TimeSpan elapsed)
        {
            long next;
            if (elapsed.Ticks <= 0)
            {
                next = (long)size * 2;
            }
            else
            {
                double ideal = size * (_TargetChunkTime.TotalMilliseconds / elapsed.TotalMilliseconds);
                next = ideal > Int32.MaxValue ? Int32.MaxValue : (long)ideal;
                if (next > (long)size * 2) next = (long)size * 2;
                if (next < size / 2) next = size / 2;
            }

            if (next > Int32.MaxValue) next = Int32.MaxValue;
            lock (_Lock)
            {
                _ChunkSize = Clamp((int)next);
            }
        }

        // Waits while a writer queue is over the threshold. Returns true when the wait reached MaxPressureWait, so
        // the next statement runs at the minimum size anyway.
        private async Task<bool> WaitForWritersAsync(CancellationToken token)
        {
            Func<double>? source = PressureSource;
            if (source == null || source() <= _PressureThreshold) return false;

            lock (_Lock)
            {
                _ChunkSize = Clamp(_ChunkSize / 2);
            }

            DateTime started = _Clock();
            try
            {
                while (source() > _PressureThreshold)
                {
                    if (_Clock() - started >= _MaxPressureWait) return true;
                    await _Delay(_PressurePollInterval, token).ConfigureAwait(false);
                }

                return false;
            }
            finally
            {
                TimeSpan waited = _Clock() - started;
                if (waited > TimeSpan.Zero) Interlocked.Add(ref _PressureWaitTicks, waited.Ticks);
            }
        }

        #endregion
    }
}
