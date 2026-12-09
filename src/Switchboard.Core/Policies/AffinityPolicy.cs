#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Session affinity options for an endpoint, used together with <c>ApiEndpoint.StickySessionEnabled</c>.
    /// The affinity key is read from <see cref="KeySource"/>; when no key source is configured, the legacy
    /// behavior applies (the <c>StickySessionHeader</c> value when configured and present, otherwise the
    /// client IP). The key is mapped to an origin with weighted rendezvous hashing, so adding, removing,
    /// ejecting, or ramping one origin moves only the clients of that origin.
    /// </summary>
    public class AffinityPolicy
    {
        #region Public-Members

        /// <summary>
        /// Where the affinity key is read from. Null (the default) selects the legacy behavior described on
        /// the class. When the configured source yields no value, the client IP is used.
        /// </summary>
        public RequestKeySourceEnum? KeySource { get; set; } = null;

        /// <summary>
        /// Name of the header, cookie, query parameter, or route parameter used by <see cref="KeySource"/>.
        /// Default is null.
        /// </summary>
        public string? KeyName { get; set; } = null;

        /// <summary>
        /// Cookie-based affinity. Takes effect even when <c>StickySessionEnabled</c> is false. Never null.
        /// </summary>
        public AffinityCookieSettings Cookie
        {
            get => _Cookie;
            set => _Cookie = value ?? new AffinityCookieSettings();
        }

        /// <summary>
        /// Name of an origin response header whose value is learned as an affinity key, for example
        /// <c>MCP-Session-Id</c>. When an origin's response carries the header, Switchboard records value to origin in
        /// the shared state store, per endpoint, and later requests carrying that value go to that origin while it is
        /// available. The request's value is read from <see cref="KeySource"/> and <see cref="KeyName"/>; when
        /// <see cref="KeySource"/> is null, from the request header with this same name. Takes effect even when
        /// <c>StickySessionEnabled</c> is false. Null or empty (the default) disables learning. Learned values are never
        /// logged.
        /// </summary>
        public string? LearnFromResponseHeader
        {
            get => _LearnFromResponseHeader;
            set => _LearnFromResponseHeader = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// How long, in seconds, a learned entry lives after it was recorded or last used; each request that uses it
        /// starts the time again. Default is 300, matching the idle timeout of MCP sessions in PepperX. Minimum is 1.
        /// Maximum is 604,800 (7 days). Values are clamped.
        /// </summary>
        public int LearnedTtlSeconds
        {
            get => _LearnedTtlSeconds;
            set => _LearnedTtlSeconds = Math.Clamp(value, 1, 604800);
        }

        /// <summary>
        /// How long, in milliseconds from the start of an origin's drain, requests already pinned to that origin by a
        /// learned entry (<see cref="LearnFromResponseHeader"/>) or an affinity cookie still go to it (decision D23).
        /// No new entry or cookie ever names a draining origin, so new sessions go elsewhere at once. When the time
        /// passes, the remaining pins move to another origin. Sticky hashing keeps no record of earlier sessions and
        /// always moves off a draining origin. 0 moves pins at once. Default is 30,000. Minimum is 0. Maximum is
        /// 3,600,000. Values are clamped.
        /// </summary>
        public int DrainTimeoutMs
        {
            get => _DrainTimeoutMs;
            set => _DrainTimeoutMs = Math.Clamp(value, 0, 3600000);
        }

        /// <summary>
        /// What learned affinity does when the store cannot be read (7.2.0): the operation threw, timed out, or the
        /// store reports itself unavailable. Default is <see cref="LearnedStoreFailureEnum.Balance"/> (the 7.1.0
        /// behavior). Cancellation by the client is never a store failure.
        /// </summary>
        public LearnedStoreFailureEnum LearnedOnStoreFailure { get; set; } = LearnedStoreFailureEnum.Balance;

        /// <summary>
        /// What happens to a learned entry when the origin it names is not available to this instance (7.2.0). Default is
        /// <see cref="LearnedUnavailableEnum.Forget"/> (the 7.1.0 behavior).
        /// </summary>
        public LearnedUnavailableEnum LearnedOnOriginUnavailable { get; set; } = LearnedUnavailableEnum.Forget;

        /// <summary>
        /// Shortest time, in seconds, between two writes this instance makes to restart one learned entry's time-to-live
        /// (7.2.0). 0 (the default) restarts it on every request that uses it, as in 7.1.0. A positive value must be less
        /// than half of <see cref="LearnedTtlSeconds"/> (validation error <c>InvalidLearnedRefreshInterval</c> otherwise;
        /// an instance running with such a value restarts the time-to-live on every request, as with 0). An entry then
        /// lives between <see cref="LearnedTtlSeconds"/> minus the interval and <see cref="LearnedTtlSeconds"/> after its
        /// last use. Minimum is 0. Maximum is 302400. Values are clamped.
        /// </summary>
        public int LearnedRefreshIntervalSeconds
        {
            get => _LearnedRefreshIntervalSeconds;
            set => _LearnedRefreshIntervalSeconds = Math.Clamp(value, 0, 302400);
        }

        #endregion

        #region Private-Members

        private AffinityCookieSettings _Cookie = new AffinityCookieSettings();
        private string? _LearnFromResponseHeader = null;
        private int _LearnedTtlSeconds = 300;
        private int _DrainTimeoutMs = 30000;
        private int _LearnedRefreshIntervalSeconds = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AffinityPolicy()
        {
        }

        #endregion
    }
}
