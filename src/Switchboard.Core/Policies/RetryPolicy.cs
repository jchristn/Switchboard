#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Refinements to the endpoint's retry behavior (<c>ApiEndpoint.MaxRetries</c>). Retries still apply only
    /// to idempotent methods and only before any response bytes reach the client.
    /// </summary>
    public class RetryPolicy
    {
        #region Public-Members

        /// <summary>
        /// Upstream status codes that are retried against another origin. Empty (the default) keeps the
        /// legacy behavior controlled by <c>ApiEndpoint.RetryOn5xx</c> (any 5xx). Transport failures are
        /// always retryable.
        /// At most 64 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxRetryStatusCodes"/>); the management API rejects more with 400.
        /// </summary>
        public List<int> RetryOnStatusCodes
        {
            get => _RetryOnStatusCodes;
            set => _RetryOnStatusCodes = value ?? new List<int>();
        }

        /// <summary>
        /// Base delay in milliseconds before a retry. The delay doubles for each further attempt up to
        /// <see cref="BackoffMaxMs"/>. Zero (the default) retries immediately. Minimum is 0. Maximum is 60,000.
        /// </summary>
        public int BackoffBaseMs
        {
            get => _BackoffBaseMs;
            set => _BackoffBaseMs = Math.Clamp(value, 0, 60000);
        }

        /// <summary>
        /// Maximum backoff delay in milliseconds. Default is 2,000. Minimum is 0. Maximum is 60,000.
        /// </summary>
        public int BackoffMaxMs
        {
            get => _BackoffMaxMs;
            set => _BackoffMaxMs = Math.Clamp(value, 0, 60000);
        }

        /// <summary>
        /// True to randomize each backoff delay between half and all of its computed value ("equal jitter"),
        /// which spreads retries from many clients. Default is true.
        /// </summary>
        public bool Jitter { get; set; } = true;

        /// <summary>
        /// Retry budget: retries may not exceed this percentage of requests in the last
        /// <see cref="BudgetWindowSeconds"/> (plus <see cref="BudgetMinRetries"/>). Protects a struggling pool
        /// from retry storms. Zero (the default) disables the budget. Minimum is 0. Maximum is 100.
        /// </summary>
        public int BudgetPercent
        {
            get => _BudgetPercent;
            set => _BudgetPercent = Math.Clamp(value, 0, 100);
        }

        /// <summary>
        /// Retries always permitted within a budget window regardless of request volume. Default is 3.
        /// Minimum is 0. Maximum is 10,000.
        /// </summary>
        public int BudgetMinRetries
        {
            get => _BudgetMinRetries;
            set => _BudgetMinRetries = Math.Clamp(value, 0, 10000);
        }

        /// <summary>
        /// Length of the retry budget window in seconds. Default is 10. Minimum is 1. Maximum is 3,600.
        /// </summary>
        public int BudgetWindowSeconds
        {
            get => _BudgetWindowSeconds;
            set => _BudgetWindowSeconds = Math.Clamp(value, 1, 3600);
        }

        /// <summary>
        /// True to honor an upstream <c>Retry-After</c> header (in seconds) on a retryable response, waiting
        /// up to <see cref="MaxRetryAfterMs"/>; a longer request skips the retry. Default is true.
        /// </summary>
        public bool RespectRetryAfter { get; set; } = true;

        /// <summary>
        /// Longest upstream <c>Retry-After</c> wait honored, in milliseconds. Default is 2,000.
        /// Minimum is 0. Maximum is 60,000.
        /// </summary>
        public int MaxRetryAfterMs
        {
            get => _MaxRetryAfterMs;
            set => _MaxRetryAfterMs = Math.Clamp(value, 0, 60000);
        }

        /// <summary>
        /// Hold-until-available (7.4.0): how long, in milliseconds, a request waits when no origin is available for it (every
        /// origin unhealthy, ejected, draining, or with weight 0, or a <c>Reject</c> pinning rule's origin unavailable)
        /// before the usual 502 or 503. While it waits, origin selection runs again every <see cref="WaitForOriginPollMs"/>,
        /// and the request goes on as soon as an origin is available. Only the first selection waits: a request that already
        /// reached an origin is retried as usual, never held, so a body already streaming to an origin is never held. Bounded
        /// by the endpoint's <c>TimeoutMs</c>; the client going away ends the wait. 0 (the default) never waits. Minimum is
        /// 0. Maximum is 300,000. Values are clamped.
        /// </summary>
        public int WaitForOriginMs
        {
            get => _WaitForOriginMs;
            set => _WaitForOriginMs = Math.Clamp(value, 0, 300000);
        }

        /// <summary>
        /// How often, in milliseconds, a request held by <see cref="WaitForOriginMs"/> looks for an available origin again.
        /// Default is 250. Minimum is 10. Maximum is 10,000. Values are clamped.
        /// </summary>
        public int WaitForOriginPollMs
        {
            get => _WaitForOriginPollMs;
            set => _WaitForOriginPollMs = Math.Clamp(value, 10, 10000);
        }

        #endregion

        #region Private-Members

        private List<int> _RetryOnStatusCodes = new List<int>();
        private int _BackoffBaseMs = 0;
        private int _BackoffMaxMs = 2000;
        private int _BudgetPercent = 0;
        private int _BudgetMinRetries = 3;
        private int _BudgetWindowSeconds = 10;
        private int _MaxRetryAfterMs = 2000;
        private int _WaitForOriginMs = 0;
        private int _WaitForOriginPollMs = 250;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RetryPolicy()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Determine whether an upstream status code is retryable under this policy.
        /// </summary>
        /// <param name="statusCode">Upstream status code.</param>
        /// <param name="retryOn5xx">The endpoint's legacy <c>RetryOn5xx</c> flag, used when no codes are listed.</param>
        /// <returns>True if the status should be retried.</returns>
        public bool IsRetryableStatus(int statusCode, bool retryOn5xx)
        {
            if (_RetryOnStatusCodes.Count > 0) return _RetryOnStatusCodes.Contains(statusCode);
            return retryOn5xx && statusCode >= 500 && statusCode <= 599;
        }

        /// <summary>
        /// Compute the backoff delay before the given retry.
        /// </summary>
        /// <param name="retryNumber">One-based retry number (1 for the first retry).</param>
        /// <param name="rng">Random source used for jitter; may be null when jitter is disabled.</param>
        /// <returns>Delay in milliseconds; zero when backoff is disabled.</returns>
        public int ComputeBackoffMs(int retryNumber, Random? rng)
        {
            if (_BackoffBaseMs <= 0 || retryNumber < 1) return 0;

            double exp = _BackoffBaseMs * Math.Pow(2, Math.Min(retryNumber - 1, 20));
            int capped = (int)Math.Min(exp, Math.Max(_BackoffMaxMs, _BackoffBaseMs));
            if (!Jitter || rng == null) return capped;

            int half = capped / 2;
            return half + rng.Next(0, capped - half + 1);
        }

        #endregion
    }
}
