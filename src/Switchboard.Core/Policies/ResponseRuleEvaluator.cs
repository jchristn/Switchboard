#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;

    /// <summary>
    /// Matches origin responses against response rules (7.4.0, <see cref="ResponseRule"/>). Status code lists are parsed
    /// once and cached; header comparisons use <see cref="MatchConditionEvaluator"/> (regular expressions with the
    /// non-backtracking engine, cached). Stateless apart from the caches; thread-safe.
    /// </summary>
    public static class ResponseRuleEvaluator
    {
        #region Private-Members

        private const int MaxCachedEntries = 1024;
        private static readonly ConcurrentDictionary<string, StatusCodeSet?> _StatusSets = new ConcurrentDictionary<string, StatusCodeSet?>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find the first rule that matches a response.
        /// </summary>
        /// <param name="rules">Rules in order; null or empty matches nothing.</param>
        /// <param name="statusCode">The origin's status code.</param>
        /// <param name="headers">The origin's response headers (content headers included); may be null.</param>
        /// <param name="skip">Optional predicate; a rule for which it returns true is passed over (for example a
        /// <c>Forward</c> rule when the request cannot be sent again). May be null.</param>
        /// <returns>Zero-based index of the first matching rule, or -1.</returns>
        public static int FindMatch(IReadOnlyList<ResponseRule>? rules, int statusCode, NameValueCollection? headers, Func<ResponseRule, bool>? skip = null)
        {
            if (rules == null || rules.Count == 0) return -1;
            for (int i = 0; i < rules.Count; i++)
            {
                ResponseRule? rule = rules[i];
                if (rule == null) continue;
                if (!Matches(rule.Match, statusCode, headers)) continue;
                if (skip != null && skip(rule)) continue;
                return i;
            }
            return -1;
        }

        /// <summary>
        /// Determine whether a response matches: its status is in <see cref="ResponseRuleMatch.StatusCodes"/> (an invalid
        /// list matches nothing) and, when <see cref="ResponseRuleMatch.Header"/> is set, the header passes the comparison.
        /// </summary>
        /// <param name="match">Match settings; null matches nothing.</param>
        /// <param name="statusCode">Status code.</param>
        /// <param name="headers">Response headers; may be null (no header present).</param>
        /// <returns>True when the response matches.</returns>
        public static bool Matches(ResponseRuleMatch? match, int statusCode, NameValueCollection? headers)
        {
            if (match == null) return false;
            StatusCodeSet? set = StatusSet(match.StatusCodes);
            if (set == null || !set.Contains(statusCode)) return false;
            if (match.Header == null) return true;

            MatchCondition condition = new MatchCondition(MatchConditionSourceEnum.Header, match.Header, match.Operator, match.Value)
            {
                IgnoreCase = match.IgnoreCase
            };
            RequestFacts view = new RequestFacts
            {
                Headers = headers ?? new NameValueCollection(StringComparer.InvariantCultureIgnoreCase)
            };
            return MatchConditionEvaluator.Evaluate(condition, view);
        }

        #endregion

        #region Private-Methods

        private static StatusCodeSet? StatusSet(string? text)
        {
            if (String.IsNullOrWhiteSpace(text)) return null;
            if (_StatusSets.Count > MaxCachedEntries) _StatusSets.Clear();
            return _StatusSets.GetOrAdd(text, t => StatusCodeSet.TryParse(t, out StatusCodeSet? parsed, out _) ? parsed : null);
        }

        #endregion
    }
}
