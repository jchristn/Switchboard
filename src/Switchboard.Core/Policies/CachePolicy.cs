#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Response caching for an endpoint. When enabled, Switchboard stores cacheable responses to <c>GET</c>
    /// requests in the response cache (<see cref="Switchboard.Core.Settings.ResponseCacheSettings"/>) and answers
    /// later requests for the same URL from it while the response is fresh, following the HTTP caching rules for
    /// a shared cache (RFC 9111): the origin's <c>Cache-Control</c>, <c>Expires</c>, <c>ETag</c>,
    /// <c>Last-Modified</c>, and <c>Vary</c> decide what is stored and for how long. Responses marked
    /// <c>private</c> or <c>no-store</c>, responses that set cookies, and streamed responses are never stored.
    /// Disabled by default.
    /// </summary>
    public class CachePolicy
    {
        #region Public-Members

        /// <summary>
        /// True to cache responses for this endpoint. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Largest response body, in bytes, that is stored. Larger responses are relayed and not stored. Default is
        /// 1,048,576 (1 MiB). Minimum is 1. Maximum is 67,108,864 (64 MiB). Values are clamped.
        /// </summary>
        public int MaxEntryBytes
        {
            get => _MaxEntryBytes;
            set => _MaxEntryBytes = Math.Clamp(value, 1, 67108864);
        }

        /// <summary>
        /// Freshness lifetime, in seconds, for a cacheable response whose origin gave none (no <c>max-age</c>,
        /// <c>s-maxage</c>, or <c>Expires</c>). 0 stores such a response only when it has a validator
        /// (<c>ETag</c> or <c>Last-Modified</c>), to be revalidated on every use. Default is 0. Minimum is 0. Maximum
        /// is 31,536,000 (one year). Values are clamped.
        /// </summary>
        public int DefaultTtlSeconds
        {
            get => _DefaultTtlSeconds;
            set => _DefaultTtlSeconds = Math.Clamp(value, 0, 31536000);
        }

        /// <summary>
        /// Request headers that always select a separate cache entry, in addition to those the origin names in
        /// <c>Vary</c>. For example <c>Accept-Language</c> when the origin varies on it without saying so. Default is
        /// empty. Null restores the default. At most 16 entries (<see cref="PolicyValidator.MaxCacheVaryHeaders"/>);
        /// the management API rejects more with 400.
        /// </summary>
        public List<string> VaryHeaders
        {
            get => _VaryHeaders;
            set => _VaryHeaders = value ?? new List<string>();
        }

        /// <summary>
        /// True to also cache responses to authenticated requests: requests carrying an <c>Authorization</c> header,
        /// and requests the endpoint's authentication policy accepted. Every authenticated caller then shares the
        /// entry, so enable this only when the responses do not depend on who is asking. Even then, a response to a
        /// request with an <c>Authorization</c> header is stored only when the origin marks it <c>public</c>, gives an
        /// <c>s-maxage</c>, or sends <c>must-revalidate</c> (RFC 9111 section 3.5). Default is false.
        /// </summary>
        public bool CacheAuthenticated { get; set; } = false;

        /// <summary>
        /// Seconds an entry that has a validator (<c>ETag</c> or <c>Last-Modified</c>) is kept after it becomes stale,
        /// so the next request can revalidate it with a conditional request instead of fetching the body again.
        /// Stale entries are served without revalidation only under <see cref="StaleWhileRevalidateSeconds"/> and
        /// <see cref="StaleIfErrorSeconds"/>, which also keep entries that long whether or not they have a validator.
        /// Default is 3,600. Minimum is 0. Maximum is 604,800
        /// (seven days). Values are clamped.
        /// </summary>
        public int StaleRetentionSeconds
        {
            get => _StaleRetentionSeconds;
            set => _StaleRetentionSeconds = Math.Clamp(value, 0, 604800);
        }

        /// <summary>
        /// True to send only one request to the origin when several requests miss the cache for the same entry at
        /// the same time; the others wait for its response and are answered from the cache. Default is true.
        /// </summary>
        public bool CoalesceMisses { get; set; } = true;

        /// <summary>
        /// Seconds past expiry during which a stale entry is served at once (<c>X-Cache: STALE</c>) while one request
        /// refreshes it from the origin (RFC 5861 <c>stale-while-revalidate</c>). The origin's own
        /// <c>stale-while-revalidate</c> directive takes precedence. Never applies to responses marked
        /// <c>must-revalidate</c>, <c>proxy-revalidate</c>, or <c>no-cache</c>, or to requests with
        /// <c>Cache-Control: no-cache</c>. Default is 0 (off). Minimum is 0. Maximum is 604,800. Values are clamped.
        /// </summary>
        public int StaleWhileRevalidateSeconds
        {
            get => _StaleWhileRevalidateSeconds;
            set => _StaleWhileRevalidateSeconds = Math.Clamp(value, 0, 604800);
        }

        /// <summary>
        /// Seconds past expiry during which a stale entry is served (<c>X-Cache: STALE</c>) instead of an error when
        /// the origin cannot answer: no origin available, a connection failure or timeout, or a 500, 502, 503, or
        /// 504 response (RFC 5861 <c>stale-if-error</c>). The origin's own <c>stale-if-error</c> directive takes
        /// precedence. Never applies to responses marked <c>must-revalidate</c>, <c>proxy-revalidate</c>, or
        /// <c>no-cache</c>. Default is 0 (off). Minimum is 0. Maximum is 604,800. Values are clamped.
        /// </summary>
        public int StaleIfErrorSeconds
        {
            get => _StaleIfErrorSeconds;
            set => _StaleIfErrorSeconds = Math.Clamp(value, 0, 604800);
        }

        #endregion

        #region Private-Members

        private int _MaxEntryBytes = 1048576;
        private int _DefaultTtlSeconds = 0;
        private List<string> _VaryHeaders = new List<string>();
        private int _StaleRetentionSeconds = 3600;
        private int _StaleWhileRevalidateSeconds = 0;
        private int _StaleIfErrorSeconds = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CachePolicy()
        {
        }

        #endregion
    }
}
