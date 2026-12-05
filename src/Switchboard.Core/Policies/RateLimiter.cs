#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Partitioned token-bucket rate limiter. Buckets are keyed by scope (typically the endpoint identifier)
    /// and partition key, refill continuously, and are evicted after being full and idle. A change to a
    /// scope's limit, window, or burst resets that scope's buckets. Thread-safe.
    /// </summary>
    public class RateLimiter
    {
        #region Public-Members

        /// <summary>
        /// Maximum number of partitions tracked before idle partitions are swept. Default is 100,000.
        /// Minimum is 100.
        /// </summary>
        public int MaxPartitions
        {
            get => _MaxPartitions;
            set => _MaxPartitions = Math.Max(100, value);
        }

        /// <summary>
        /// Number of partitions currently tracked.
        /// </summary>
        public int PartitionCount
        {
            get => _Buckets.Count;
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentDictionary<string, Bucket> _Buckets = new ConcurrentDictionary<string, Bucket>(StringComparer.Ordinal);
        private readonly Func<DateTime> _Clock;
        private int _MaxPartitions = 100000;
        private DateTime _LastSweepUtc = DateTime.MinValue;
        private readonly object _SweepLock = new object();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate using the system clock.
        /// </summary>
        public RateLimiter() : this(() => DateTime.UtcNow)
        {
        }

        /// <summary>
        /// Instantiate with a clock, for deterministic testing.
        /// </summary>
        /// <param name="clock">Function returning the current UTC time.</param>
        /// <exception cref="ArgumentNullException">Thrown when clock is null.</exception>
        public RateLimiter(Func<DateTime> clock)
        {
            _Clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Try to consume one token.
        /// </summary>
        /// <param name="scope">Scope, for example the endpoint identifier.</param>
        /// <param name="key">Partition key, for example the client IP.</param>
        /// <param name="policy">Policy.</param>
        /// <returns>Decision; never null.</returns>
        /// <exception cref="ArgumentNullException">Thrown when policy is null.</exception>
        public RateLimitDecision TryAcquire(string scope, string key, RateLimitPolicy policy)
        {
            ArgumentNullException.ThrowIfNull(policy);
            scope ??= "";
            key ??= "";

            DateTime now = _Clock();
            int capacity = policy.EffectiveBurst;
            double ratePerSecond = (double)policy.PermitLimit / policy.WindowSeconds;
            string signature = capacity + "/" + policy.PermitLimit + "/" + policy.WindowSeconds;
            string bucketKey = scope + "\u0001" + key;

            MaybeSweep(now);

            Bucket bucket = _Buckets.GetOrAdd(bucketKey, _ => new Bucket(capacity, now, signature));

            RateLimitDecision decision = new RateLimitDecision { Limit = capacity, Key = key };
            lock (bucket)
            {
                if (bucket.Signature != signature)
                {
                    bucket.Tokens = capacity;
                    bucket.LastRefillUtc = now;
                    bucket.Signature = signature;
                }

                double elapsed = Math.Max(0, (now - bucket.LastRefillUtc).TotalSeconds);
                bucket.Tokens = Math.Min(capacity, bucket.Tokens + elapsed * ratePerSecond);
                bucket.LastRefillUtc = now;
                bucket.LastSeenUtc = now;

                if (bucket.Tokens >= 1.0)
                {
                    bucket.Tokens -= 1.0;
                    decision.Allowed = true;
                    decision.RetryAfterSeconds = 0;
                }
                else
                {
                    decision.Allowed = false;
                    double needed = 1.0 - bucket.Tokens;
                    decision.RetryAfterSeconds = Math.Max(1, (int)Math.Ceiling(needed / ratePerSecond));
                }

                decision.Remaining = Math.Max(0, (int)Math.Floor(bucket.Tokens));
                double missing = capacity - bucket.Tokens;
                decision.ResetSeconds = missing <= 0 ? 0 : (int)Math.Ceiling(missing / ratePerSecond);
            }

            return decision;
        }

        /// <summary>
        /// Remove every partition for a scope, or all partitions when scope is null.
        /// </summary>
        /// <param name="scope">Scope; null clears everything.</param>
        public void Reset(string? scope = null)
        {
            if (scope == null)
            {
                _Buckets.Clear();
                return;
            }
            string prefix = scope + "\u0001";
            foreach (string k in _Buckets.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                _Buckets.TryRemove(k, out _);
        }

        #endregion

        #region Private-Methods

        private void MaybeSweep(DateTime now)
        {
            bool overCapacity = _Buckets.Count >= _MaxPartitions;
            if (!overCapacity && (now - _LastSweepUtc).TotalSeconds < 60) return;
            if (!System.Threading.Monitor.TryEnter(_SweepLock)) return;
            try
            {
                _LastSweepUtc = now;
                List<string> stale = new List<string>();
                foreach (KeyValuePair<string, Bucket> kvp in _Buckets)
                {
                    // An idle bucket that has refilled completely behaves exactly like a new one.
                    if ((now - kvp.Value.LastSeenUtc).TotalSeconds > 3600) stale.Add(kvp.Key);
                }
                foreach (string k in stale) _Buckets.TryRemove(k, out _);

                if (_Buckets.Count >= _MaxPartitions)
                {
                    foreach (string k in _Buckets.OrderBy(b => b.Value.LastSeenUtc).Take(_Buckets.Count / 10 + 1).Select(b => b.Key).ToList())
                        _Buckets.TryRemove(k, out _);
                }
            }
            finally
            {
                System.Threading.Monitor.Exit(_SweepLock);
            }
        }

        private class Bucket
        {
            public double Tokens;
            public DateTime LastRefillUtc;
            public DateTime LastSeenUtc;
            public string Signature;

            public Bucket(int capacity, DateTime now, string signature)
            {
                Tokens = capacity;
                LastRefillUtc = now;
                LastSeenUtc = now;
                Signature = signature;
            }
        }

        #endregion
    }
}
