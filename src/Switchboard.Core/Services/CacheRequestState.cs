#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using Switchboard.Core.Caching;
    using Switchboard.Core.Policies;

    /// <summary>
    /// A request's state in the response cache while it goes to the origin.
    /// </summary>
    internal class CacheRequestState
    {
        /// <summary>
        /// The endpoint's cache policy.
        /// </summary>
        public CachePolicy Policy { get; set; } = new CachePolicy();

        /// <summary>
        /// Key prefix for the request's URL.
        /// </summary>
        public string BaseKey { get; set; } = "";

        /// <summary>
        /// True when the request is not eligible for the cache: it goes to the origin as sent, nothing is stored,
        /// and the response says <c>X-Cache: BYPASS</c>.
        /// </summary>
        public bool Bypass { get; set; } = false;

        /// <summary>
        /// True when the origin's response may be stored (a GET); false for HEAD.
        /// </summary>
        public bool CanStore { get; set; } = false;

        /// <summary>
        /// A stale entry with a validator, revalidated with a conditional request; null when there is none.
        /// </summary>
        public CachedResponse? Stale { get; set; } = null;

        /// <summary>
        /// True when the request was authenticated: it carried an <c>Authorization</c> header or passed the
        /// endpoint's authentication (an API key in another header counts). Its response is stored only when the
        /// origin marks it shareable (<c>public</c>, <c>s-maxage</c>, or <c>must-revalidate</c>).
        /// </summary>
        public bool RequestHadAuthorization { get; set; } = false;

        /// <summary>
        /// When the request to the origin was sent (UTC), for the stored entry's age.
        /// </summary>
        public DateTime RequestTimeUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The leader's ticket when concurrent misses are coalesced; disposing it releases the waiters.
        /// </summary>
        public ResponseCacheService.FillTicket? Ticket { get; set; } = null;

        /// <summary>
        /// A stale entry within its stale-if-error window, served instead of an error when the origin fails; null when
        /// there is none.
        /// </summary>
        public CachedResponse? Fallback { get; set; } = null;

        /// <summary>
        /// True when the client was already answered from a stale entry (stale-while-revalidate) and the request to
        /// the origin only refreshes the cache: nothing more is sent to the client, and a client that leaves does not
        /// cancel it.
        /// </summary>
        public bool RefreshOnly { get; set; } = false;

        /// <summary>
        /// The stale-while-revalidate refresh lease, so only one refresh per entry runs; disposed when the request ends.
        /// </summary>
        public IDisposable? RefreshLease { get; set; } = null;
    }
}
