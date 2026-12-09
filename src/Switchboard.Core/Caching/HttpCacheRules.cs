#nullable enable

namespace Switchboard.Core.Caching
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using Switchboard.Core.Policies;

    /// <summary>
    /// The HTTP caching rules for a shared cache (RFC 9111) that the response cache applies: which requests may be
    /// answered from the cache, which responses may be stored and for how long, conditional request evaluation
    /// (RFC 9110 section 13), and cache keys.
    /// </summary>
    public static class HttpCacheRules
    {
        #region Public-Members

        /// <summary>
        /// Statuses that are cacheable by default (RFC 9110 section 15.1): stored with a heuristic (the endpoint's
        /// default TTL) or a validator when the origin gives no explicit freshness.
        /// </summary>
        public static readonly IReadOnlyCollection<int> CacheableStatuses = new HashSet<int> { 200, 203, 204, 300, 301, 308, 404, 405, 410, 414, 501 };

        /// <summary>
        /// Headers from a 304 response that do not replace the stored ones when an entry is revalidated.
        /// </summary>
        public static readonly IReadOnlyCollection<string> NotUpdatedBy304 = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Content-Length", "Content-Encoding", "Content-Type", "Content-Range", "Transfer-Encoding", "Age"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a <c>Cache-Control</c> value into lowercase directive names and their values (unquoted; null for a
        /// directive without a value). The first occurrence of a directive wins.
        /// </summary>
        /// <param name="value">Header value, several headers joined with commas; may be null.</param>
        /// <returns>Directives.</returns>
        public static Dictionary<string, string?> ParseCacheControl(string? value)
        {
            Dictionary<string, string?> directives = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (String.IsNullOrWhiteSpace(value)) return directives;

            foreach (string part in SplitOutsideQuotes(value))
            {
                string p = part.Trim();
                if (p.Length == 0) continue;
                int eq = p.IndexOf('=');
                string name = (eq < 0 ? p : p.Substring(0, eq)).Trim().ToLowerInvariant();
                string? arg = eq < 0 ? null : p.Substring(eq + 1).Trim();
                if (arg != null && arg.Length >= 2 && arg[0] == '"' && arg[arg.Length - 1] == '"') arg = arg.Substring(1, arg.Length - 2);
                if (name.Length > 0 && !directives.ContainsKey(name)) directives[name] = arg;
            }

            return directives;
        }

        private static double StaleWindow(CachedResponse entry, int policySeconds, string directive)
        {
            ArgumentNullException.ThrowIfNull(entry);
            Dictionary<string, string?> cc = ParseCacheControl(entry.Header("Cache-Control"));
            if (cc.ContainsKey("must-revalidate") || cc.ContainsKey("proxy-revalidate") || cc.ContainsKey("no-cache")) return 0;
            long? own = Seconds(cc, directive);
            return own.HasValue ? Math.Min(own.Value, 604800) : policySeconds;
        }

        /// <summary>
        /// A directive's delta-seconds value: null when absent or not a non-negative integer.
        /// </summary>
        /// <param name="directives">Directives.</param>
        /// <param name="name">Directive name (lowercase).</param>
        /// <returns>Seconds or null.</returns>
        public static long? Seconds(Dictionary<string, string?> directives, string name)
        {
            if (!directives.TryGetValue(name, out string? arg) || arg == null) return null;
            if (!Int64.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)) return null;
            return seconds;
        }

        /// <summary>
        /// What a request's own directives ask of the cache.
        /// </summary>
        /// <param name="requestHeaders">Request headers.</param>
        /// <returns>The request's cache intent.</returns>
        public static RequestCacheIntent ReadRequest(NameValueCollection? requestHeaders)
        {
            Dictionary<string, string?> cc = ParseCacheControl(requestHeaders?.Get("cache-control"));
            RequestCacheIntent intent = new RequestCacheIntent();
            intent.NoStore = cc.ContainsKey("no-store");
            intent.OnlyIfCached = cc.ContainsKey("only-if-cached");
            intent.MaxAgeSeconds = Seconds(cc, "max-age");

            bool pragmaNoCache = cc.Count == 0
                && (requestHeaders?.Get("pragma") ?? "").IndexOf("no-cache", StringComparison.OrdinalIgnoreCase) >= 0;
            intent.NoCache = cc.ContainsKey("no-cache") || pragmaNoCache || intent.MaxAgeSeconds == 0;
            return intent;
        }

        /// <summary>
        /// Decide whether a response may be stored, and compute its freshness lifetime.
        /// </summary>
        /// <param name="policy">Endpoint cache policy.</param>
        /// <param name="statusCode">Response status.</param>
        /// <param name="headers">Response headers (without Content-Type and Content-Length).</param>
        /// <param name="bodyLength">Body length in bytes.</param>
        /// <param name="requestHadAuthorization">True when the request carried an <c>Authorization</c> header.</param>
        /// <param name="responseTimeUtc">When the response was received.</param>
        /// <returns>The decision.</returns>
        public static StoreDecision DecideStore(CachePolicy policy, int statusCode, NameValueCollection headers, long bodyLength, bool requestHadAuthorization, DateTime responseTimeUtc)
        {
            ArgumentNullException.ThrowIfNull(policy);
            ArgumentNullException.ThrowIfNull(headers);

            if (!CacheableStatuses.Contains(statusCode)) return StoreDecision.No("status");
            if (bodyLength > policy.MaxEntryBytes) return StoreDecision.No("too_large");

            Dictionary<string, string?> cc = ParseCacheControl(headers.Get("cache-control"));
            if (cc.ContainsKey("no-store")) return StoreDecision.No("no_store");
            if (cc.ContainsKey("private")) return StoreDecision.No("private");
            if (headers.Get("set-cookie") != null) return StoreDecision.No("set_cookie");
            if (VaryIncludesStar(headers.Get("vary"))) return StoreDecision.No("vary_star");
            if (requestHadAuthorization && !cc.ContainsKey("public") && !cc.ContainsKey("s-maxage") && !cc.ContainsKey("must-revalidate"))
                return StoreDecision.No("authorization");

            double freshness = FreshnessSeconds(cc, headers, policy, responseTimeUtc);
            bool hasValidator = headers.Get("etag") != null || headers.Get("last-modified") != null;
            if (freshness <= 0 && !hasValidator) return StoreDecision.No("not_fresh");

            return new StoreDecision { Storable = true, FreshnessSeconds = Math.Max(0, freshness) };
        }

        /// <summary>
        /// Freshness lifetime (RFC 9111 section 4.2.1): <c>s-maxage</c>, then <c>max-age</c>, then <c>Expires</c>
        /// minus <c>Date</c>, then the endpoint's default TTL. <c>no-cache</c> makes it 0 (revalidate every time).
        /// </summary>
        /// <param name="cc">Response Cache-Control directives.</param>
        /// <param name="headers">Response headers.</param>
        /// <param name="policy">Endpoint cache policy.</param>
        /// <param name="responseTimeUtc">When the response was received, used when it has no valid Date.</param>
        /// <returns>Seconds; 0 or less means stale on arrival.</returns>
        public static double FreshnessSeconds(Dictionary<string, string?> cc, NameValueCollection headers, CachePolicy policy, DateTime responseTimeUtc)
        {
            if (cc.ContainsKey("no-cache")) return 0;
            long? sMaxAge = Seconds(cc, "s-maxage");
            if (sMaxAge.HasValue) return sMaxAge.Value;
            long? maxAge = Seconds(cc, "max-age");
            if (maxAge.HasValue) return maxAge.Value;

            string? expires = headers.Get("expires");
            if (expires != null)
            {
                // An invalid Expires (such as "0") means already expired.
                if (!TryParseHttpDate(expires, out DateTime expiresUtc)) return 0;
                DateTime dateUtc = TryParseHttpDate(headers.Get("date"), out DateTime d) ? d : responseTimeUtc;
                return (expiresUtc - dateUtc).TotalSeconds;
            }

            return policy.DefaultTtlSeconds;
        }

        /// <summary>
        /// Seconds past expiry an entry may be served stale while it is refreshed (<c>stale-while-revalidate</c>):
        /// the response's directive when present, otherwise the policy's. Zero when the response forbids serving it
        /// stale (<c>must-revalidate</c>, <c>proxy-revalidate</c>, <c>no-cache</c>).
        /// </summary>
        /// <param name="entry">Stored entry.</param>
        /// <param name="policy">Endpoint cache policy.</param>
        /// <returns>Seconds.</returns>
        public static double StaleWhileRevalidateSeconds(CachedResponse entry, CachePolicy policy)
        {
            return StaleWindow(entry, policy.StaleWhileRevalidateSeconds, "stale-while-revalidate");
        }

        /// <summary>
        /// Seconds past expiry an entry may be served stale when the origin fails (<c>stale-if-error</c>): the
        /// response's directive when present, otherwise the policy's. Zero when the response forbids serving it
        /// stale (<c>must-revalidate</c>, <c>proxy-revalidate</c>, <c>no-cache</c>).
        /// </summary>
        /// <param name="entry">Stored entry.</param>
        /// <param name="policy">Endpoint cache policy.</param>
        /// <returns>Seconds.</returns>
        public static double StaleIfErrorSeconds(CachedResponse entry, CachePolicy policy)
        {
            return StaleWindow(entry, policy.StaleIfErrorSeconds, "stale-if-error");
        }

        /// <summary>
        /// True when an entry is stale but still within a window of seconds past its expiry.
        /// </summary>
        /// <param name="entry">Entry; may be null.</param>
        /// <param name="windowSeconds">Seconds past expiry.</param>
        /// <param name="nowUtc">Now (UTC).</param>
        /// <returns>True when it may be served stale.</returns>
        public static bool WithinStaleWindow(CachedResponse? entry, double windowSeconds, DateTime nowUtc)
        {
            if (entry == null || windowSeconds <= 0) return false;
            double age = entry.AgeSeconds(nowUtc);
            return age >= entry.FreshnessSeconds && age < entry.FreshnessSeconds + windowSeconds;
        }

        /// <summary>
        /// The corrected initial age of a response (RFC 9111 section 4.2.3).
        /// </summary>
        /// <param name="headers">Response headers.</param>
        /// <param name="requestTimeUtc">When the request was sent.</param>
        /// <param name="responseTimeUtc">When the response was received.</param>
        /// <returns>Seconds.</returns>
        public static double InitialAgeSeconds(NameValueCollection headers, DateTime requestTimeUtc, DateTime responseTimeUtc)
        {
            double apparentAge = TryParseHttpDate(headers.Get("date"), out DateTime dateUtc)
                ? Math.Max(0, (responseTimeUtc - dateUtc).TotalSeconds)
                : 0;
            double ageValue = Int64.TryParse(headers.Get("age"), NumberStyles.None, CultureInfo.InvariantCulture, out long age) ? age : 0;
            double responseDelay = Math.Max(0, (responseTimeUtc - requestTimeUtc).TotalSeconds);
            return Math.Max(apparentAge, ageValue + responseDelay);
        }

        /// <summary>
        /// Build a stored entry from an origin response.
        /// </summary>
        /// <param name="statusCode">Status.</param>
        /// <param name="contentType">Content type; may be null.</param>
        /// <param name="headers">End-to-end response headers.</param>
        /// <param name="body">Body.</param>
        /// <param name="originIdentifier">Origin identifier.</param>
        /// <param name="requestTimeUtc">When the request was sent.</param>
        /// <param name="responseTimeUtc">When the response was received.</param>
        /// <param name="freshnessSeconds">Freshness lifetime.</param>
        /// <returns>The entry.</returns>
        public static CachedResponse BuildEntry(int statusCode, string? contentType, NameValueCollection headers, byte[] body, string? originIdentifier, DateTime requestTimeUtc, DateTime responseTimeUtc, double freshnessSeconds)
        {
            CachedResponse entry = new CachedResponse
            {
                StatusCode = statusCode,
                ContentType = contentType,
                OriginIdentifier = originIdentifier,
                ResponseTimeUtc = responseTimeUtc,
                InitialAgeSeconds = InitialAgeSeconds(headers, requestTimeUtc, responseTimeUtc),
                FreshnessSeconds = freshnessSeconds,
                Body = body ?? Array.Empty<byte>()
            };

            foreach (string? name in headers.AllKeys)
            {
                if (String.IsNullOrEmpty(name) || name.Equals("Age", StringComparison.OrdinalIgnoreCase)) continue;
                string[]? values = headers.GetValues(name);
                if (values == null) continue;
                foreach (string v in values) entry.Headers.Add(new KeyValuePair<string, string>(name, v));
            }

            return entry;
        }

        /// <summary>
        /// Update a stored entry from a 304 response to a revalidation (RFC 9111 section 4.3.4): headers in the 304
        /// replace the stored ones (except those describing the body), and its freshness is recomputed.
        /// </summary>
        /// <param name="entry">Stored entry.</param>
        /// <param name="notModifiedHeaders">Headers of the 304.</param>
        /// <param name="policy">Endpoint cache policy.</param>
        /// <param name="requestTimeUtc">When the revalidation request was sent.</param>
        /// <param name="responseTimeUtc">When the 304 was received.</param>
        /// <returns>The updated entry (a new instance sharing the body).</returns>
        public static CachedResponse Revalidated(CachedResponse entry, NameValueCollection notModifiedHeaders, CachePolicy policy, DateTime requestTimeUtc, DateTime responseTimeUtc)
        {
            NameValueCollection merged = entry.ToHeaderCollection();
            foreach (string? name in notModifiedHeaders.AllKeys)
            {
                if (String.IsNullOrEmpty(name) || NotUpdatedBy304.Contains(name)) continue;
                merged.Remove(name);
                string[]? values = notModifiedHeaders.GetValues(name);
                if (values == null) continue;
                foreach (string v in values) merged.Add(name, v);
            }

            double freshness = FreshnessSeconds(ParseCacheControl(merged.Get("cache-control")), merged, policy, responseTimeUtc);
            CachedResponse updated = BuildEntry(entry.StatusCode, entry.ContentType, merged, entry.Body, entry.OriginIdentifier, requestTimeUtc, responseTimeUtc, Math.Max(0, freshness));
            updated.InitialAgeSeconds = InitialAgeSeconds(notModifiedHeaders, requestTimeUtc, responseTimeUtc);
            return updated;
        }

        /// <summary>
        /// True when a request's conditional headers match a stored response, so the answer is 304 Not Modified
        /// (RFC 9110 section 13.2.2): <c>If-None-Match</c> (weak comparison) when present, otherwise
        /// <c>If-Modified-Since</c> against <c>Last-Modified</c>.
        /// </summary>
        /// <param name="requestHeaders">Request headers.</param>
        /// <param name="etag">The response's ETag; may be null.</param>
        /// <param name="lastModified">The response's Last-Modified; may be null.</param>
        /// <returns>True when the client's copy is current.</returns>
        public static bool NotModified(NameValueCollection? requestHeaders, string? etag, string? lastModified)
        {
            if (requestHeaders == null) return false;

            string? ifNoneMatch = requestHeaders.Get("if-none-match");
            if (ifNoneMatch != null)
            {
                if (etag == null) return false;
                string target = WeakTag(etag);
                foreach (string candidate in SplitOutsideQuotes(ifNoneMatch))
                {
                    string c = candidate.Trim();
                    if (c == "*" || String.Equals(WeakTag(c), target, StringComparison.Ordinal)) return true;
                }
                return false;
            }

            string? ifModifiedSince = requestHeaders.Get("if-modified-since");
            if (ifModifiedSince != null
                && lastModified != null
                && TryParseHttpDate(ifModifiedSince, out DateTime since)
                && TryParseHttpDate(lastModified, out DateTime modified))
            {
                return modified <= since;
            }

            return false;
        }

        /// <summary>
        /// The request headers that select a cache entry: those the response names in <c>Vary</c> plus the policy's
        /// own, lowercased, distinct, and sorted.
        /// </summary>
        /// <param name="responseVary">The response's Vary header; may be null.</param>
        /// <param name="policy">Endpoint cache policy.</param>
        /// <returns>Header names.</returns>
        public static List<string> VaryNames(string? responseVary, CachePolicy policy)
        {
            SortedSet<string> names = new SortedSet<string>(StringComparer.Ordinal);
            if (!String.IsNullOrWhiteSpace(responseVary))
            {
                foreach (string n in responseVary.Split(','))
                {
                    string name = n.Trim().ToLowerInvariant();
                    if (name.Length > 0 && name != "*") names.Add(name);
                }
            }
            foreach (string n in policy.VaryHeaders)
            {
                string name = (n ?? "").Trim().ToLowerInvariant();
                if (name.Length > 0) names.Add(name);
            }
            return names.ToList();
        }

        /// <summary>
        /// A short hash of the request's values for the given headers: requests that differ in any of them get
        /// different entries. An absent header and an empty one are distinct.
        /// </summary>
        /// <param name="names">Header names from <see cref="VaryNames"/>.</param>
        /// <param name="requestHeaders">Request headers.</param>
        /// <returns>Hex hash; empty when there are no names.</returns>
        public static string VaryHash(IReadOnlyList<string> names, NameValueCollection? requestHeaders)
        {
            if (names == null || names.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            foreach (string name in names)
            {
                string? value = requestHeaders?.Get(name);
                sb.Append(name).Append('\n').Append(value == null ? "\u0000" : NormalizeSpace(value)).Append('\n');
            }
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(hash, 0, 12).ToLowerInvariant();
        }

        /// <summary>
        /// The key prefix shared by every entry for one URL on one endpoint:
        /// <c>{endpoint}|{path and query}|{scheme}://{host}|</c>. Purging <c>{endpoint}|{path}</c> removes a path and
        /// everything under it.
        /// </summary>
        /// <param name="endpointIdentifier">Endpoint identifier.</param>
        /// <param name="pathAndQuery">Request path and query, as received.</param>
        /// <param name="scheme">Client-facing scheme.</param>
        /// <param name="host">Client-facing host (with port when not the default).</param>
        /// <returns>Key prefix.</returns>
        public static string BaseKey(string endpointIdentifier, string pathAndQuery, string? scheme, string? host)
        {
            return endpointIdentifier + "|" + KeyPart(pathAndQuery) + "|" + (scheme ?? "http").ToLowerInvariant() + "://" + KeyPart((host ?? "").ToLowerInvariant()) + "|";
        }

        /// <summary>
        /// The key prefix of a URL's entries in the partition a decision hook chose with
        /// <see cref="GatewayDecision.CacheVaryKey"/>: <see cref="BaseKey(string, string, string, string)"/> followed by
        /// <c>vary={key}|</c>. It starts with the URL's key, so purging the URL or the endpoint (and invalidation after an
        /// unsafe request) removes every partition, and it never equals or prefixes an entry of the shared partition.
        /// </summary>
        /// <param name="endpointIdentifier">Endpoint identifier.</param>
        /// <param name="pathAndQuery">Request path and query, as received.</param>
        /// <param name="scheme">Client-facing scheme.</param>
        /// <param name="host">Client-facing host (with port when not the default).</param>
        /// <param name="varyKey">The decision's cache vary key; null returns the shared key.</param>
        /// <returns>Key prefix.</returns>
        public static string BaseKey(string endpointIdentifier, string pathAndQuery, string? scheme, string? host, string? varyKey)
        {
            string baseKey = BaseKey(endpointIdentifier, pathAndQuery, scheme, host);
            return varyKey == null ? baseKey : baseKey + "vary=" + KeyPart(varyKey) + "|";
        }

        /// <summary>
        /// The prefix that matches every entry of an endpoint for one exact path and query.
        /// </summary>
        /// <param name="endpointIdentifier">Endpoint identifier.</param>
        /// <param name="pathAndQuery">Path and query.</param>
        /// <returns>Key prefix.</returns>
        public static string UrlPrefix(string endpointIdentifier, string pathAndQuery)
        {
            return endpointIdentifier + "|" + KeyPart(pathAndQuery) + "|";
        }

        /// <summary>
        /// The prefix that matches every entry of an endpoint whose path and query start with a string.
        /// </summary>
        /// <param name="endpointIdentifier">Endpoint identifier.</param>
        /// <param name="pathPrefix">Path prefix; null or empty matches every path.</param>
        /// <returns>Key prefix.</returns>
        public static string PathPrefix(string endpointIdentifier, string? pathPrefix)
        {
            return endpointIdentifier + "|" + KeyPart(pathPrefix ?? "");
        }

        /// <summary>
        /// Escape the key separator in a key part, so a part never contains <c>|</c>.
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <returns>Escaped value.</returns>
        public static string KeyPart(string? value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            return value.Replace("%", "%25", StringComparison.Ordinal).Replace("|", "%7C", StringComparison.Ordinal);
        }

        /// <summary>
        /// Parse an HTTP date (IMF-fixdate, or the obsolete RFC 850 and asctime forms).
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <param name="utc">Parsed time (UTC).</param>
        /// <returns>True when parsed.</returns>
        public static bool TryParseHttpDate(string? value, out DateTime utc)
        {
            utc = default;
            if (String.IsNullOrWhiteSpace(value)) return false;
            string[] formats = { "r", "dddd, dd-MMM-yy HH:mm:ss 'GMT'", "ddd MMM d HH:mm:ss yyyy", "ddd MMM dd HH:mm:ss yyyy" };
            if (DateTime.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowInnerWhite, out DateTime parsed))
            {
                utc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
                return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods

        private static bool VaryIncludesStar(string? vary)
        {
            if (String.IsNullOrEmpty(vary)) return false;
            foreach (string n in vary.Split(',')) if (n.Trim() == "*") return true;
            return false;
        }

        private static string WeakTag(string tag)
        {
            string t = tag.Trim();
            return t.StartsWith("W/", StringComparison.Ordinal) ? t.Substring(2) : t;
        }

        private static string NormalizeSpace(string value)
        {
            StringBuilder sb = new StringBuilder(value.Length);
            bool space = false;
            foreach (char c in value.Trim())
            {
                if (c == ' ' || c == '\t')
                {
                    if (!space) sb.Append(' ');
                    space = true;
                }
                else
                {
                    sb.Append(c);
                    space = false;
                }
            }
            return sb.ToString();
        }

        private static List<string> SplitOutsideQuotes(string value)
        {
            List<string> parts = new List<string>();
            StringBuilder current = new StringBuilder();
            bool quoted = false;
            foreach (char c in value)
            {
                if (c == '"') quoted = !quoted;
                if (c == ',' && !quoted)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            parts.Add(current.ToString());
            return parts;
        }

        #endregion
    }
}
