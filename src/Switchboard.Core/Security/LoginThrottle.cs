#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;

    /// <summary>
    /// Counts failed sign-in attempts per key (a client address or a username) in a sliding window and blocks a key
    /// that reaches <see cref="MaxFailures"/> failures until the oldest failure in the window ages out. In-memory and
    /// per instance. Thread-safe.
    /// </summary>
    public class LoginThrottle
    {
        #region Public-Members

        /// <summary>
        /// Failures within <see cref="Window"/> that block a key. Default 10; minimum 1, maximum 1000.
        /// </summary>
        public int MaxFailures
        {
            get => _MaxFailures;
            set
            {
                if (value < 1) value = 1;
                if (value > 1000) value = 1000;
                _MaxFailures = value;
            }
        }

        /// <summary>
        /// Sliding window. Default 5 minutes; minimum 1 second, maximum 24 hours.
        /// </summary>
        public TimeSpan Window
        {
            get => _Window;
            set
            {
                if (value < TimeSpan.FromSeconds(1)) value = TimeSpan.FromSeconds(1);
                if (value > TimeSpan.FromHours(24)) value = TimeSpan.FromHours(24);
                _Window = value;
            }
        }

        /// <summary>
        /// Clock. Defaults to <see cref="DateTime.UtcNow"/>; replaceable for tests. Never null.
        /// </summary>
        public Func<DateTime> Clock
        {
            get => _Clock;
            set => _Clock = value ?? throw new ArgumentNullException(nameof(Clock));
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, Queue<DateTime>> _Failures = new ConcurrentDictionary<string, Queue<DateTime>>(StringComparer.Ordinal);
        private int _MaxFailures = 10;
        private TimeSpan _Window = TimeSpan.FromMinutes(5);
        private Func<DateTime> _Clock = () => DateTime.UtcNow;
        private int _Operations = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LoginThrottle()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a key is blocked.
        /// </summary>
        /// <param name="key">Key; null or empty is never blocked.</param>
        /// <param name="retryAfterSeconds">Seconds until the key is unblocked (at least 1), or 0 when not blocked.</param>
        /// <returns>True when blocked.</returns>
        public bool IsBlocked(string? key, out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            if (String.IsNullOrEmpty(key)) return false;
            if (!_Failures.TryGetValue(key, out Queue<DateTime>? queue)) return false;

            DateTime now = _Clock();
            lock (queue)
            {
                Trim(queue, now);
                if (queue.Count < _MaxFailures) return false;
                DateTime oldest = queue.Peek();
                double seconds = (oldest.Add(_Window) - now).TotalSeconds;
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(seconds));
                return true;
            }
        }

        /// <summary>
        /// Record a failed attempt for a key.
        /// </summary>
        /// <param name="key">Key; null or empty is ignored.</param>
        public void RecordFailure(string? key)
        {
            if (String.IsNullOrEmpty(key)) return;
            DateTime now = _Clock();
            Queue<DateTime> queue = _Failures.GetOrAdd(key, _ => new Queue<DateTime>());
            lock (queue)
            {
                Trim(queue, now);
                queue.Enqueue(now);
                while (queue.Count > _MaxFailures) queue.Dequeue();
            }

            if (System.Threading.Interlocked.Increment(ref _Operations) % 256 == 0) Prune(now);
        }

        /// <summary>
        /// Forget the failures recorded for a key (for example after a successful sign-in for a username).
        /// </summary>
        /// <param name="key">Key; null or empty is ignored.</param>
        public void Reset(string? key)
        {
            if (String.IsNullOrEmpty(key)) return;
            _Failures.TryRemove(key, out _);
        }

        #endregion

        #region Private-Methods

        private void Trim(Queue<DateTime> queue, DateTime now)
        {
            while (queue.Count > 0 && queue.Peek().Add(_Window) <= now) queue.Dequeue();
        }

        private void Prune(DateTime now)
        {
            foreach (KeyValuePair<string, Queue<DateTime>> kvp in _Failures)
            {
                bool empty;
                lock (kvp.Value)
                {
                    Trim(kvp.Value, now);
                    empty = kvp.Value.Count == 0;
                }

                if (empty) _Failures.TryRemove(kvp.Key, out _);
            }
        }

        #endregion
    }
}
