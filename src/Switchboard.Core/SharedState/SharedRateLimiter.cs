#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;
    using System.Collections.Concurrent;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Telemetry;

    /// <summary>
    /// Rate limits with <see cref="RateLimitScopeEnum.Shared"/> scope, counted in a shared state store with a sliding
    /// window counter. Time is cut into fixed windows of <see cref="RateLimitPolicy.WindowSeconds"/>, aligned to the
    /// Unix epoch, with one counter per window and partition. A request increments the current window's counter and
    /// reads the previous one; the estimate is <c>previous * (1 - elapsed fraction of the current window) + current</c>,
    /// and the request is allowed while the estimate is at most <see cref="RateLimitPolicy.PermitLimit"/>. A rejected
    /// request takes its increment back, so rejections do not use up the limit. Counters expire after two windows.
    /// When the store fails, <see cref="RateLimitPolicy.OnStoreFailure"/> decides (per-instance token bucket, or no
    /// limit), and the store is not tried again for <see cref="RetryAfterFailureMs"/>. Thread-safe.
    /// </summary>
    public sealed class SharedRateLimiter
    {
        #region Public-Members

        /// <summary>
        /// The store counters are kept in. Never null.
        /// </summary>
        public ISharedStateStore Store => _Store;

        /// <summary>
        /// The per-instance limiter used for <see cref="RateLimitStoreFailureEnum.LocalFallback"/>. Never null.
        /// </summary>
        public RateLimiter LocalFallback => _LocalFallback;

        /// <summary>
        /// After a store failure, how long, in milliseconds, requests skip the store and use the failure behavior
        /// straight away, so a store that times out does not slow every request down. Default is 1,000. Minimum is 0
        /// (always try the store). Maximum is 60,000. Values are clamped.
        /// </summary>
        public int RetryAfterFailureMs
        {
            get => _RetryAfterFailureMs;
            set => _RetryAfterFailureMs = Math.Clamp(value, 0, 60000);
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[SharedRateLimiter] ";
        private readonly ISharedStateStore _Store;
        private readonly RateLimiter _LocalFallback;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, long> _LastWarningTicks = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private int _RetryAfterFailureMs = 1000;
        private long _SkipStoreUntilTicks = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store for the counters. Cannot be null.</param>
        /// <param name="localFallback">Per-instance limiter for <see cref="RateLimitStoreFailureEnum.LocalFallback"/>. Cannot be null.</param>
        /// <param name="logging">Logging module for store failure warnings; may be null.</param>
        /// <param name="clock">UTC clock, for tests; null uses <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when store or localFallback is null.</exception>
        public SharedRateLimiter(ISharedStateStore store, RateLimiter localFallback, LoggingModule? logging = null, Func<DateTime>? clock = null)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _LocalFallback = localFallback ?? throw new ArgumentNullException(nameof(localFallback));
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one request against a shared limit.
        /// </summary>
        /// <param name="scope">Scope, normally the endpoint identifier. Null is treated as empty.</param>
        /// <param name="key">Partition key, for example the client IP. Null is treated as empty. Never logged.</param>
        /// <param name="policy">Policy. Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Decision; never null. <see cref="RateLimitDecision.Enforced"/> is false when the store failed and the policy fails open.</returns>
        /// <exception cref="ArgumentNullException">Thrown when policy is null.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        public async Task<RateLimitDecision> TryAcquireAsync(string? scope, string? key, RateLimitPolicy policy, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(policy);
            scope ??= "";
            key ??= "";

            DateTime now = _Clock();
            if (now.Ticks < Interlocked.Read(ref _SkipStoreUntilTicks))
                return OnFailure(scope, key, policy, null);

            long windowMs = policy.WindowSeconds * 1000L;
            long unixMs = (long)(now - DateTime.UnixEpoch).TotalMilliseconds;
            long windowIndex = unixMs / windowMs;
            double elapsedFraction = (double)(unixMs % windowMs) / windowMs;
            string currentKey = SharedStateKeys.RateLimit(scope, policy.WindowSeconds, key, windowIndex);
            string previousKey = SharedStateKeys.RateLimit(scope, policy.WindowSeconds, key, windowIndex - 1);
            TimeSpan ttl = TimeSpan.FromMilliseconds(windowMs * 2);

            long current;
            long previous;
            try
            {
                Task<long> increment = _Store.IncrementAsync(currentKey, 1, ttl, token);
                Task<string?> read = _Store.GetAsync(previousKey, token);
                await Task.WhenAll(increment, read).ConfigureAwait(false);
                current = increment.Result;
                previous = ParseCount(read.Result);
            }
            catch (SharedStateStoreException e) when (!token.IsCancellationRequested)
            {
                // Measured from the failure, not the start: a timeout may have taken a while.
                Interlocked.Exchange(ref _SkipStoreUntilTicks, _Clock().Ticks + TimeSpan.TicksPerMillisecond * _RetryAfterFailureMs);
                return OnFailure(scope, key, policy, e);
            }

            int limit = policy.PermitLimit;
            double estimate = previous * (1.0 - elapsedFraction) + current;
            RateLimitDecision decision = new RateLimitDecision { Limit = limit, Key = key };
            double windowSecondsLeft = (1.0 - elapsedFraction) * policy.WindowSeconds;
            decision.ResetSeconds = Math.Max(1, (int)Math.Ceiling(windowSecondsLeft));

            if (estimate <= limit)
            {
                decision.Allowed = true;
                decision.Remaining = Math.Max(0, (int)Math.Floor(limit - estimate));
                decision.RetryAfterSeconds = 0;
                return decision;
            }

            // Rejected: give the increment back, so only admitted requests count.
            current -= 1;
            try
            {
                await _Store.IncrementAsync(currentKey, -1, ttl, token).ConfigureAwait(false);
            }
            catch (SharedStateStoreException)
            {
                // The counter stays one high until the window ends, which errs on the strict side.
            }

            decision.Allowed = false;
            decision.Remaining = 0;
            decision.RetryAfterSeconds = RetryAfterSeconds(previous, current, limit, elapsedFraction, policy.WindowSeconds);
            return decision;
        }

        /// <summary>
        /// Seconds until a request would be allowed again, given the counts of the previous and current windows (admitted
        /// requests only). At least 1.
        /// </summary>
        /// <param name="previous">Count of the previous window.</param>
        /// <param name="current">Count of the current window.</param>
        /// <param name="limit">Permit limit.</param>
        /// <param name="elapsedFraction">Elapsed fraction of the current window, from 0 to 1.</param>
        /// <param name="windowSeconds">Window length in seconds.</param>
        /// <returns>Seconds; at least 1.</returns>
        public static int RetryAfterSeconds(long previous, long current, int limit, double elapsedFraction, int windowSeconds)
        {
            // A new request is allowed when previous * (1 - f) + current + 1 <= limit.
            double room = limit - 1 - current;
            double seconds;
            if (room >= 0 && previous > 0)
            {
                double target = 1.0 - room / previous;
                seconds = Math.Max(0, (target - elapsedFraction) * windowSeconds);
            }
            else if (room >= 0)
            {
                seconds = 0;
            }
            else
            {
                // The current window is full: wait for it to become the previous window and fade enough.
                double untilNextWindow = (1.0 - elapsedFraction) * windowSeconds;
                double fade = current <= 0 ? 0 : Math.Max(0, 1.0 - (double)(limit - 1) / current);
                seconds = untilNextWindow + fade * windowSeconds;
            }
            return Math.Max(1, (int)Math.Ceiling(seconds));
        }

        #endregion

        #region Private-Methods

        private static long ParseCount(string? text)
        {
            if (String.IsNullOrEmpty(text)) return 0;
            if (Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)) return Math.Max(0, value);
            return 0;
        }

        private RateLimitDecision OnFailure(string scope, string key, RateLimitPolicy policy, SharedStateStoreException? error)
        {
            bool failOpen = policy.OnStoreFailure == RateLimitStoreFailureEnum.FailOpen;
            SharedStateTelemetry.RecordRateLimitStoreFailure(scope, failOpen
                ? SharedStateTelemetry.StoreFailureAction.FailOpen
                : SharedStateTelemetry.StoreFailureAction.LocalFallback);
            WarnOnce(scope, failOpen, error);

            if (failOpen)
                return new RateLimitDecision { Allowed = true, Enforced = false, Limit = policy.PermitLimit, Key = key, StoreFallback = true };

            RateLimitDecision local = _LocalFallback.TryAcquire(scope, key, policy);
            local.StoreFallback = true;
            return local;
        }

        private void WarnOnce(string scope, bool failOpen, SharedStateStoreException? error)
        {
            if (_Logging == null) return;
            long now = DateTime.UtcNow.Ticks;
            long last = _LastWarningTicks.GetOrAdd(scope, 0);
            if (now - last < TimeSpan.TicksPerMinute) return;
            if (!_LastWarningTicks.TryUpdate(scope, now, last)) return;

            string reason = error != null ? error.Message : "the " + _Store.Name + " store failed moments ago";
            _Logging.Warn(_Header + "shared rate limit for endpoint " + scope + " cannot use the " + _Store.Name + " store ("
                + reason + "); " + (failOpen ? "requests are let through without a limit (FailOpen)" : "the limit is enforced per instance (LocalFallback)")
                + " until it answers again");
        }

        #endregion
    }
}
