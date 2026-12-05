#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// Result of a rate-limit check.
    /// </summary>
    public class RateLimitDecision
    {
        #region Public-Members

        /// <summary>
        /// True when the request is permitted.
        /// </summary>
        public bool Allowed { get; set; } = true;

        /// <summary>
        /// Bucket capacity (the <c>RateLimit-Limit</c> value).
        /// </summary>
        public int Limit { get; set; } = 0;

        /// <summary>
        /// Whole tokens remaining after this request (the <c>RateLimit-Remaining</c> value).
        /// </summary>
        public int Remaining { get; set; } = 0;

        /// <summary>
        /// Seconds until the bucket is full again (the <c>RateLimit-Reset</c> value).
        /// </summary>
        public int ResetSeconds { get; set; } = 0;

        /// <summary>
        /// Seconds until a token is available (the <c>Retry-After</c> value on a 429). Zero when allowed.
        /// </summary>
        public int RetryAfterSeconds { get; set; } = 0;

        /// <summary>
        /// Partition key the request was counted against.
        /// </summary>
        public string Key { get; set; } = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RateLimitDecision()
        {
        }

        #endregion
    }
}
