#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Per-client token-bucket rate limit for an endpoint. Each partition (one per key, for example per
    /// client IP) holds up to <see cref="Burst"/> tokens and is refilled at <see cref="PermitLimit"/> tokens
    /// per <see cref="WindowSeconds"/>. A request consumes one token; a request that finds the bucket empty
    /// is rejected with 429 Too Many Requests and a <c>Retry-After</c> header. Limits are enforced per
    /// Switchboard instance unless <see cref="Scope"/> is <see cref="RateLimitScopeEnum.Shared"/>, which counts
    /// in the shared state store with a sliding window instead. This limit is independent of the per-origin concurrency limit
    /// (<c>OriginServer.RateLimitRequestsThreshold</c>), which protects origins rather than the service.
    /// </summary>
    public class RateLimitPolicy
    {
        #region Public-Members

        /// <summary>
        /// True to enforce the limit. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Number of requests permitted per window, which is also the refill amount. Default is 100.
        /// Minimum is 1. Maximum is 1,000,000. Values are clamped into range.
        /// </summary>
        public int PermitLimit
        {
            get => _PermitLimit;
            set => _PermitLimit = Math.Clamp(value, 1, 1000000);
        }

        /// <summary>
        /// Window length in seconds over which <see cref="PermitLimit"/> tokens are refilled. Default is 60.
        /// Minimum is 1. Maximum is 86,400. Values are clamped into range.
        /// </summary>
        public int WindowSeconds
        {
            get => _WindowSeconds;
            set => _WindowSeconds = Math.Clamp(value, 1, 86400);
        }

        /// <summary>
        /// Maximum number of tokens a partition can hold, allowing short bursts above the steady rate.
        /// Zero (the default) means the burst equals <see cref="PermitLimit"/>. Minimum is 0. Maximum is
        /// 1,000,000. Values are clamped into range.
        /// </summary>
        public int Burst
        {
            get => _Burst;
            set => _Burst = Math.Clamp(value, 0, 1000000);
        }

        /// <summary>
        /// Where the partition key is read from. Default is <see cref="RequestKeySourceEnum.ClientIp"/>.
        /// When the configured source yields no value (for example a missing header), the client IP is used.
        /// </summary>
        public RequestKeySourceEnum KeySource { get; set; } = RequestKeySourceEnum.ClientIp;

        /// <summary>
        /// Name of the header, cookie, query parameter, or route parameter used by <see cref="KeySource"/>.
        /// Ignored for ClientIp, AuthIdentity, and Global. Default is null.
        /// </summary>
        public string? KeyName { get; set; } = null;

        /// <summary>
        /// True to add <c>RateLimit-Limit</c>, <c>RateLimit-Remaining</c>, and <c>RateLimit-Reset</c> headers
        /// to responses. <c>Retry-After</c> is always sent on a 429. Default is true.
        /// </summary>
        public bool IncludeHeaders { get; set; } = true;

        /// <summary>
        /// Where requests are counted. Default is <see cref="RateLimitScopeEnum.Instance"/>: a token bucket in each
        /// Switchboard instance's memory. <see cref="RateLimitScopeEnum.Shared"/> counts in the shared state store with
        /// a sliding window counter of <see cref="PermitLimit"/> requests per <see cref="WindowSeconds"/>, so the limit
        /// holds across instances; <see cref="Burst"/> does not apply to it. With the <c>Memory</c> shared state store,
        /// Shared scope counts per instance too.
        /// </summary>
        public RateLimitScopeEnum Scope { get; set; } = RateLimitScopeEnum.Instance;

        /// <summary>
        /// What <see cref="RateLimitScopeEnum.Shared"/> scope does when the shared state store cannot be reached.
        /// Default is <see cref="RateLimitStoreFailureEnum.LocalFallback"/> (enforce the limit per instance meanwhile).
        /// Ignored in <see cref="RateLimitScopeEnum.Instance"/> scope.
        /// </summary>
        public RateLimitStoreFailureEnum OnStoreFailure { get; set; } = RateLimitStoreFailureEnum.LocalFallback;

        /// <summary>
        /// Effective bucket capacity: <see cref="Burst"/> when greater than zero, otherwise <see cref="PermitLimit"/>.
        /// </summary>
        public int EffectiveBurst
        {
            get => _Burst > 0 ? _Burst : _PermitLimit;
        }

        #endregion

        #region Private-Members

        private int _PermitLimit = 100;
        private int _WindowSeconds = 60;
        private int _Burst = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RateLimitPolicy()
        {
        }

        #endregion
    }
}
