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

        #endregion

        #region Private-Members

        private AffinityCookieSettings _Cookie = new AffinityCookieSettings();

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
