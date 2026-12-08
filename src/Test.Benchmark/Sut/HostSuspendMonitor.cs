namespace Test.Benchmark.Sut
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Threading;

    /// <summary>
    /// Keeps the machine awake while the harness runs and records every window in which it did not run anyway, so a
    /// run that spans one is reported incomplete instead of as a latency regression.
    /// </summary>
    /// <remarks>
    /// On macOS it holds an idle-sleep assertion (<c>caffeinate -i -s -w</c> on the harness process); on Windows it
    /// calls <c>SetThreadExecutionState</c> from its watch thread. Neither stops a sleep the user asks for (closing
    /// the lid on battery). A watch thread wakes every 250 ms: when the wall clock moved more than 1 s beyond the
    /// monotonic clock (which stops during system sleep on macOS and Linux), it records a <c>sleep</c>; when the
    /// monotonic clock moved more than 3 s, a <c>freeze</c> (the process was stopped or starved). Thread safe.
    /// </remarks>
    public sealed class HostSuspendMonitor : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Wall-clock gap beyond the monotonic clock, in seconds, recorded as a sleep. Default 1.
        /// </summary>
        public const double SleepThresholdSeconds = 1.0;

        /// <summary>
        /// Monotonic gap between two watch ticks, in seconds, recorded as a freeze. Default 3.
        /// </summary>
        public const double FreezeThresholdSeconds = 3.0;

        /// <summary>
        /// True when the sleep assertion is held (macOS <c>caffeinate</c> started, or Windows execution state set).
        /// </summary>
        public bool KeepingAwake
        {
            get { return Volatile.Read(ref _KeepingAwake) == 1; }
        }

        #endregion

        #region Private-Members

        private const int TickMs = 250;
        private const uint EsContinuous = 0x80000000;
        private const uint EsSystemRequired = 0x00000001;

        private readonly object _Lock = new object();
        private readonly List<HostSuspension> _Suspensions = new List<HostSuspension>();
        private readonly ManualResetEventSlim _Stop = new ManualResetEventSlim(false);
        private Thread? _Thread = null;
        private Process? _Caffeinate = null;
        private int _KeepingAwake = 0;
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a monitor; call <see cref="Start"/> to begin.
        /// </summary>
        public HostSuspendMonitor()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Take the sleep assertion and start the watch thread. Idempotent. Failing to take the assertion is not an
        /// error: the watch still runs.
        /// </summary>
        public void Start()
        {
            if (_Thread != null) return;
            if (OperatingSystem.IsMacOS()) StartCaffeinate();
            _Thread = new Thread(Watch) { IsBackground = true, Name = "host-suspend-monitor", Priority = ThreadPriority.AboveNormal };
            _Thread.Start();
        }

        /// <summary>
        /// The windows recorded that ended at or after <paramref name="sinceUtc"/>.
        /// </summary>
        /// <param name="sinceUtc">Earliest end time (UTC).</param>
        /// <returns>Copies, oldest first. Never null.</returns>
        public List<HostSuspension> Since(DateTime sinceUtc)
        {
            lock (_Lock)
            {
                return _Suspensions
                    .Where(s => s.StartUtc.AddSeconds(s.Seconds) >= sinceUtc)
                    .Select(s => new HostSuspension { StartUtc = s.StartUtc, Seconds = s.Seconds, Kind = s.Kind })
                    .ToList();
            }
        }

        /// <summary>
        /// Classify one watch interval. Public so the rule can be checked without sleeping a machine.
        /// </summary>
        /// <param name="wallSeconds">Wall-clock seconds that passed.</param>
        /// <param name="monotonicSeconds">Monotonic seconds that passed.</param>
        /// <param name="endUtc">Wall-clock time at the end of the interval (UTC).</param>
        /// <returns>The suspension, or null when the interval was normal.</returns>
        public static HostSuspension? Classify(double wallSeconds, double monotonicSeconds, DateTime endUtc)
        {
            double tickSeconds = TickMs / 1000.0;
            if (wallSeconds - monotonicSeconds > SleepThresholdSeconds)
                return new HostSuspension { Kind = "sleep", Seconds = wallSeconds - tickSeconds, StartUtc = endUtc.AddSeconds(-wallSeconds + tickSeconds) };
            if (monotonicSeconds > FreezeThresholdSeconds)
                return new HostSuspension { Kind = "freeze", Seconds = monotonicSeconds - tickSeconds, StartUtc = endUtc.AddSeconds(-monotonicSeconds + tickSeconds) };
            return null;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            _Stop.Set();
            _Thread?.Join(2000);
            Process? caffeinate = Interlocked.Exchange(ref _Caffeinate, null);
            if (caffeinate != null)
            {
                try
                {
                    if (!caffeinate.HasExited) caffeinate.Kill();
                }
                catch (InvalidOperationException)
                {
                }
                caffeinate.Dispose();
            }
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private void StartCaffeinate()
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo("caffeinate")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                info.ArgumentList.Add("-i");
                info.ArgumentList.Add("-s");
                info.ArgumentList.Add("-w");
                info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _Caffeinate = Process.Start(info);
                if (_Caffeinate != null) Interlocked.Exchange(ref _KeepingAwake, 1);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Console.Error.WriteLine("Could not start caffeinate; the machine may sleep during the run (pmset -g log shows it).");
            }
        }

        private void Watch()
        {
            if (OperatingSystem.IsWindows() && SetThreadExecutionState(EsContinuous | EsSystemRequired) != 0)
                Interlocked.Exchange(ref _KeepingAwake, 1);

            DateTime lastWall = DateTime.UtcNow;
            long lastMono = Stopwatch.GetTimestamp();
            while (!_Stop.Wait(TickMs))
            {
                DateTime wall = DateTime.UtcNow;
                long mono = Stopwatch.GetTimestamp();
                HostSuspension? suspension = Classify((wall - lastWall).TotalSeconds, Stopwatch.GetElapsedTime(lastMono, mono).TotalSeconds, wall);
                lastWall = wall;
                lastMono = mono;
                if (suspension == null) continue;

                lock (_Lock)
                {
                    _Suspensions.Add(suspension);
                }
                Console.Error.WriteLine("Host " + suspension.Describe() + ": the harness did not run (nor the server, if the machine slept); results spanning it are not comparable.");
            }

            if (OperatingSystem.IsWindows()) SetThreadExecutionState(EsContinuous);
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        #endregion
    }
}
