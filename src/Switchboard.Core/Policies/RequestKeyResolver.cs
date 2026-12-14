#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Reads a per-request key (rate-limit partition, affinity key, pinning key, load-balancing hash key) from a request.
    /// Stateless and thread-safe.
    /// </summary>
    public static class RequestKeyResolver
    {
        #region Public-Members

        /// <summary>
        /// Key returned for <see cref="RequestKeySourceEnum.Global"/>.
        /// </summary>
        public static string GlobalKey
        {
            get => "*";
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Resolve a key.
        /// </summary>
        /// <param name="facts">Request facts; may be null (returns null).</param>
        /// <param name="source">Key source.</param>
        /// <param name="name">Header, cookie, query, or route parameter name; ignored for other sources.</param>
        /// <returns>The key, or null when the source yields no non-empty value.</returns>
        public static string? Resolve(RequestFacts? facts, RequestKeySourceEnum source, string? name)
        {
            if (facts == null) return null;
            string? value = null;

            switch (source)
            {
                case RequestKeySourceEnum.ClientIp:
                    value = facts.ClientIp;
                    break;
                case RequestKeySourceEnum.Header:
                    if (!String.IsNullOrWhiteSpace(name)) value = facts.Headers.Get(name.Trim());
                    break;
                case RequestKeySourceEnum.Cookie:
                    if (!String.IsNullOrWhiteSpace(name) && facts.Cookies.TryGetValue(name.Trim(), out string? cookie)) value = cookie;
                    break;
                case RequestKeySourceEnum.Query:
                    if (!String.IsNullOrWhiteSpace(name)) value = facts.Query.Get(name.Trim());
                    break;
                case RequestKeySourceEnum.RouteParameter:
                    if (!String.IsNullOrWhiteSpace(name)) value = facts.RouteParameters.Get(name.Trim());
                    break;
                case RequestKeySourceEnum.AuthIdentity:
                    value = facts.Identity;
                    break;
                case RequestKeySourceEnum.Global:
                    value = GlobalKey;
                    break;
                case RequestKeySourceEnum.Path:
                    value = facts.Path;
                    break;
            }

            return String.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// Resolve a key, falling back to the client IP when the source yields nothing.
        /// </summary>
        /// <param name="facts">Request facts; may be null (returns null).</param>
        /// <param name="source">Key source.</param>
        /// <param name="name">Name for the source.</param>
        /// <returns>The key or client IP; null only when both are unavailable.</returns>
        public static string? ResolveOrClientIp(RequestFacts? facts, RequestKeySourceEnum source, string? name)
        {
            string? key = Resolve(facts, source, name);
            if (key != null) return key;
            return String.IsNullOrEmpty(facts?.ClientIp) ? null : facts!.ClientIp;
        }

        #endregion
    }
}
