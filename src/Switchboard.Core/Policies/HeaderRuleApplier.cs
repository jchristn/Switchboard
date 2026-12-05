#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;

    /// <summary>
    /// Applies header rules to a header collection. Hop-by-hop and framing headers can never be added, set,
    /// or removed by a rule. Stateless and thread-safe (the header collection itself is not).
    /// </summary>
    public static class HeaderRuleApplier
    {
        #region Public-Members

        /// <summary>
        /// Headers no rule may touch: hop-by-hop headers and message framing headers.
        /// </summary>
        public static IReadOnlyCollection<string> ProtectedHeaders
        {
            get => _Protected;
        }

        /// <summary>
        /// Hop-by-hop headers stripped from origin responses before they are relayed to clients.
        /// </summary>
        public static IReadOnlyCollection<string> HopByHopResponseHeaders
        {
            get => _HopByHopResponse;
        }

        #endregion

        #region Private-Members

        private static readonly HashSet<string> _Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "connection",
            "content-length",
            "keep-alive",
            "proxy-connection",
            "te",
            "trailer",
            "transfer-encoding",
            "upgrade"
        };

        private static readonly HashSet<string> _HopByHopResponse = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "connection",
            "keep-alive",
            "proxy-authenticate",
            "proxy-connection",
            "te",
            "trailer",
            "upgrade"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Determine whether a header name may be changed by a rule.
        /// </summary>
        /// <param name="name">Header name; may be null.</param>
        /// <returns>True when the header is protected (or the name is empty).</returns>
        public static bool IsProtected(string? name)
        {
            if (String.IsNullOrWhiteSpace(name)) return true;
            return _Protected.Contains(name.Trim());
        }

        /// <summary>
        /// Apply the rules for one phase, in order.
        /// </summary>
        /// <param name="rules">Rules; may be null.</param>
        /// <param name="phase">Phase to apply.</param>
        /// <param name="headers">Headers to modify.</param>
        /// <param name="facts">Request facts for template expansion; may be null.</param>
        /// <param name="isBlocked">Optional predicate; a header it reports as blocked cannot be added or set.</param>
        /// <returns>Number of rules applied.</returns>
        /// <exception cref="ArgumentNullException">Thrown when headers is null.</exception>
        public static int Apply(
            IEnumerable<HeaderRule>? rules,
            HeaderRulePhaseEnum phase,
            NameValueCollection headers,
            RequestFacts? facts,
            Func<string, bool>? isBlocked = null)
        {
            ArgumentNullException.ThrowIfNull(headers);
            if (rules == null) return 0;

            int applied = 0;
            foreach (HeaderRule rule in rules)
            {
                if (rule == null || rule.Phase != phase) continue;
                if (IsProtected(rule.Name)) continue;

                switch (rule.Action)
                {
                    case HeaderRuleActionEnum.Remove:
                        headers.Remove(rule.Name);
                        applied++;
                        break;

                    case HeaderRuleActionEnum.Set:
                        if (isBlocked != null && isBlocked(rule.Name)) continue;
                        headers.Remove(rule.Name);
                        headers.Add(rule.Name, HeaderTemplate.Expand(rule.Value, facts));
                        applied++;
                        break;

                    case HeaderRuleActionEnum.Add:
                        if (isBlocked != null && isBlocked(rule.Name)) continue;
                        headers.Add(rule.Name, HeaderTemplate.Expand(rule.Value, facts));
                        applied++;
                        break;
                }
            }

            return applied;
        }

        /// <summary>
        /// Remove hop-by-hop headers (and any header named in a <c>Connection</c> header) from a response
        /// header collection.
        /// </summary>
        /// <param name="headers">Headers; may be null.</param>
        public static void StripHopByHop(NameValueCollection? headers)
        {
            if (headers == null) return;

            string? connection = headers.Get("connection");
            if (!String.IsNullOrEmpty(connection))
            {
                foreach (string token in connection.Split(','))
                {
                    string t = token.Trim();
                    if (t.Length > 0 && !t.Equals("close", StringComparison.OrdinalIgnoreCase) && !t.Equals("keep-alive", StringComparison.OrdinalIgnoreCase))
                        headers.Remove(t);
                }
            }

            foreach (string name in _HopByHopResponse) headers.Remove(name);
        }

        #endregion
    }
}
