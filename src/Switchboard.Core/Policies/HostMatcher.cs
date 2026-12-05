#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Scores how specifically an endpoint's host list matches a request host. Stateless and thread-safe.
    /// </summary>
    public static class HostMatcher
    {
        #region Public-Members

        /// <summary>
        /// Score for no match.
        /// </summary>
        public static int NoMatch => 0;

        /// <summary>
        /// Score for an endpoint that serves any host (empty list or <c>*</c>).
        /// </summary>
        public static int AnyHost => 1;

        /// <summary>
        /// Score for a wildcard match (<c>*.example.com</c>).
        /// </summary>
        public static int WildcardHost => 2;

        /// <summary>
        /// Score for an exact match.
        /// </summary>
        public static int ExactHost => 3;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Score a request host against a host list.
        /// </summary>
        /// <param name="hosts">Endpoint hosts; null or empty means any host.</param>
        /// <param name="requestHost">Request host; may include a port; may be null (matches only "any").</param>
        /// <returns><see cref="NoMatch"/>, <see cref="AnyHost"/>, <see cref="WildcardHost"/>, or <see cref="ExactHost"/>.</returns>
        public static int Score(IReadOnlyCollection<string>? hosts, string? requestHost)
        {
            if (hosts == null || hosts.Count == 0) return AnyHost;

            string? host = RequestFacts.NormalizeHost(requestHost);
            int best = NoMatch;

            foreach (string entry in hosts)
            {
                if (String.IsNullOrWhiteSpace(entry)) continue;
                string pattern = entry.Trim().ToLowerInvariant().TrimEnd('.');

                if (pattern == "*")
                {
                    best = Math.Max(best, AnyHost);
                    continue;
                }

                if (host == null) continue;

                if (pattern.StartsWith("*.", StringComparison.Ordinal))
                {
                    string suffix = pattern.Substring(1);
                    if (host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.Ordinal))
                        best = Math.Max(best, WildcardHost);
                    continue;
                }

                string normalizedPattern = RequestFacts.NormalizeHost(pattern) ?? pattern;
                if (String.Equals(normalizedPattern, host, StringComparison.Ordinal)) return ExactHost;
            }

            return best;
        }

        /// <summary>
        /// Determine whether a host pattern is well formed: an exact name, <c>*</c>, or <c>*.</c> followed by a name.
        /// </summary>
        /// <param name="pattern">Pattern; may be null.</param>
        /// <returns>True if valid.</returns>
        public static bool IsValidPattern(string? pattern)
        {
            if (String.IsNullOrWhiteSpace(pattern)) return false;
            string p = pattern.Trim();
            if (p == "*") return true;
            if (p.StartsWith("*.", StringComparison.Ordinal)) p = p.Substring(2);
            if (p.Length == 0 || p.Contains('*') || p.Contains('/') || p.Contains(' ')) return false;
            return Uri.CheckHostName(RequestFacts.NormalizeHost(p) ?? "") != UriHostNameType.Unknown;
        }

        #endregion
    }
}
