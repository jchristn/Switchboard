#nullable enable

namespace Switchboard.Core.Services
{
    using System;

    /// <summary>
    /// Per-request retry bookkeeping shared between the retry loop and each proxy attempt.
    /// Not thread-safe; used by one request at a time.
    /// </summary>
    internal class ProxyAttemptState
    {
        #region Public-Members

        /// <summary>
        /// Reserves a retry against the retry budget; returns false when the budget is exhausted.
        /// </summary>
        public Func<bool> TryReserveRetry { get; set; } = () => true;

        /// <summary>
        /// True when the previous attempt already reserved the next retry.
        /// </summary>
        public bool RetryReserved { get; set; } = false;

        /// <summary>
        /// Delay requested by an upstream Retry-After header, in milliseconds.
        /// </summary>
        public int RetryAfterMs { get; set; } = 0;

        /// <summary>
        /// Phase that timed out on the last attempt (connect, response_headers, idle), or null.
        /// </summary>
        public string? TimeoutPhase { get; set; } = null;

        /// <summary>
        /// Value of a Set-Cookie header to add for cookie affinity, or null.
        /// </summary>
        public string? AffinityCookie { get; set; } = null;

        /// <summary>
        /// Rate-limit decision whose headers are added to the response, or null.
        /// </summary>
        public Switchboard.Core.Policies.RateLimitDecision? RateLimit { get; set; } = null;

        #endregion
    }
}
