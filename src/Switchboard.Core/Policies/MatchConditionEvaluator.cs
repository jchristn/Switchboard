#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Evaluates route match conditions against a request. Regular expressions (non-backtracking where the pattern
    /// allows, 7.4.0) and CIDR lists are built once per distinct value and cached. Composed expressions are evaluated by
    /// <see cref="MatchExpressionEvaluator"/>. Thread-safe.
    /// </summary>
    public static class MatchConditionEvaluator
    {
        #region Public-Members

        /// <summary>
        /// Timeout for regular expression evaluation. A timeout counts as no match. Default is 100 ms.
        /// </summary>
        public static TimeSpan RegexTimeout
        {
            get => _RegexTimeout;
        }

        #endregion

        #region Private-Members

        private static readonly TimeSpan _RegexTimeout = TimeSpan.FromMilliseconds(100);
        private const int MaxCachedEntries = 4096;
        private static readonly ConcurrentDictionary<string, Regex?> _Regexes = new ConcurrentDictionary<string, Regex?>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, IpAddressMatcher> _CidrMatchers = new ConcurrentDictionary<string, IpAddressMatcher>(StringComparer.Ordinal);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Determine whether every condition holds.
        /// </summary>
        /// <param name="conditions">Conditions; null or empty always holds.</param>
        /// <param name="facts">Request facts; null fails any condition.</param>
        /// <returns>True if all conditions hold.</returns>
        public static bool All(IEnumerable<MatchCondition>? conditions, RequestFacts? facts)
        {
            if (conditions == null) return true;
            foreach (MatchCondition c in conditions)
            {
                if (c == null) continue;
                if (!Evaluate(c, facts)) return false;
            }
            return true;
        }

        /// <summary>
        /// Evaluate one condition.
        /// </summary>
        /// <param name="condition">Condition.</param>
        /// <param name="facts">Request facts; null returns false.</param>
        /// <returns>True if the condition holds.</returns>
        /// <exception cref="ArgumentNullException">Thrown when condition is null.</exception>
        public static bool Evaluate(MatchCondition condition, RequestFacts? facts)
        {
            ArgumentNullException.ThrowIfNull(condition);
            if (facts == null) return false;

            bool present;
            string? value;
            switch (condition.Source)
            {
                case MatchConditionSourceEnum.Header:
                    string[]? headerValues = facts.Headers.GetValues(condition.Name);
                    present = headerValues != null;
                    value = present ? String.Join(",", headerValues!) : null;
                    break;
                case MatchConditionSourceEnum.Query:
                    string[]? queryValues = facts.Query.GetValues(condition.Name);
                    present = queryValues != null;
                    value = present ? String.Join(",", queryValues!) : null;
                    break;
                case MatchConditionSourceEnum.Cookie:
                    present = facts.Cookies.TryGetValue(condition.Name, out value);
                    break;
                case MatchConditionSourceEnum.Method:
                    value = facts.Method;
                    present = true;
                    break;
                case MatchConditionSourceEnum.Path:
                    value = facts.Path;
                    present = true;
                    break;
                case MatchConditionSourceEnum.Host:
                    value = facts.Host;
                    present = value != null;
                    break;
                case MatchConditionSourceEnum.ClientIp:
                    value = facts.ClientIp;
                    present = !String.IsNullOrEmpty(value);
                    break;
                default:
                    return false;
            }

            StringComparison cmp = condition.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string expected = condition.Value ?? "";

            switch (condition.Operator)
            {
                case MatchConditionOperatorEnum.Present:
                    return present;
                case MatchConditionOperatorEnum.Absent:
                    return !present;
                case MatchConditionOperatorEnum.Equals:
                    return present && String.Equals(value, expected, cmp);
                case MatchConditionOperatorEnum.NotEquals:
                    return !present || !String.Equals(value, expected, cmp);
                case MatchConditionOperatorEnum.Prefix:
                    return present && value!.StartsWith(expected, cmp);
                case MatchConditionOperatorEnum.Suffix:
                    return present && value!.EndsWith(expected, cmp);
                case MatchConditionOperatorEnum.Contains:
                    return present && value!.IndexOf(expected, cmp) >= 0;
                case MatchConditionOperatorEnum.In:
                    if (!present) return false;
                    return expected.Split(',').Select(v => v.Trim()).Any(v => String.Equals(v, value, cmp));
                case MatchConditionOperatorEnum.Regex:
                    if (!present) return false;
                    Regex? regex = GetRegex(expected, condition.IgnoreCase);
                    if (regex == null) return false;
                    try
                    {
                        return regex.IsMatch(value!);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        return false;
                    }
                case MatchConditionOperatorEnum.Cidr:
                    if (!present) return false;
                    return GetCidrMatcher(expected).Contains(value);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Determine whether a condition reads a named attribute (a header, query parameter, or cookie), so its
        /// <see cref="MatchCondition.Name"/> is used. Method, Path, Host, and ClientIp take no name.
        /// </summary>
        /// <param name="source">Source.</param>
        /// <returns>True when the name is used.</returns>
        public static bool UsesName(MatchConditionSourceEnum source)
        {
            return source == MatchConditionSourceEnum.Header
                || source == MatchConditionSourceEnum.Query
                || source == MatchConditionSourceEnum.Cookie;
        }

        /// <summary>
        /// Determine whether a <see cref="MatchConditionOperatorEnum.Cidr"/> value is valid: one or more comma-separated
        /// IP addresses or CIDR ranges.
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <param name="error">Error message when invalid.</param>
        /// <returns>True if valid.</returns>
        public static bool IsValidCidrList(string? value, out string? error)
        {
            error = null;
            if (String.IsNullOrWhiteSpace(value))
            {
                error = "Cidr value is required: one or more comma-separated IP addresses or CIDR ranges.";
                return false;
            }
            foreach (string entry in value.Split(','))
            {
                if (!IpAddressMatcher.TryParseEntry(entry, out _))
                {
                    error = "'" + entry.Trim() + "' is not a valid IP address or CIDR range.";
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Determine whether a regular expression is valid.
        /// </summary>
        /// <param name="pattern">Pattern; may be null.</param>
        /// <param name="error">Error message when invalid.</param>
        /// <returns>True if valid.</returns>
        public static bool IsValidRegex(string? pattern, out string? error)
        {
            return IsValidRegex(pattern, false, out error);
        }

        /// <summary>
        /// Determine whether a regular expression is valid (7.4.0), optionally also for the non-backtracking engine
        /// (<see cref="RegexOptions.NonBacktracking"/>: no backreferences, lookarounds, atomic groups, or conditionals),
        /// which match expressions require.
        /// </summary>
        /// <param name="pattern">Pattern; may be null.</param>
        /// <param name="requireNonBacktracking">True to require a pattern the non-backtracking engine accepts.</param>
        /// <param name="error">Error message when invalid.</param>
        /// <returns>True if valid.</returns>
        public static bool IsValidRegex(string? pattern, bool requireNonBacktracking, out string? error)
        {
            error = null;
            if (pattern == null)
            {
                error = "Regex value is required.";
                return false;
            }
            try
            {
                _ = new Regex(pattern, RegexOptions.CultureInvariant, _RegexTimeout);
            }
            catch (ArgumentException e)
            {
                error = e.Message;
                return false;
            }
            if (!requireNonBacktracking) return true;
            try
            {
                _ = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, _RegexTimeout);
                return true;
            }
            catch (NotSupportedException e)
            {
                error = "the pattern needs the backtracking engine, which match expressions do not use (no backreferences, lookarounds, atomic groups, or conditionals): " + e.Message;
                return false;
            }
        }

        #endregion

        #region Private-Methods

        private static Regex? GetRegex(string pattern, bool ignoreCase)
        {
            string key = (ignoreCase ? "i:" : "s:") + pattern;
            if (_Regexes.Count > MaxCachedEntries) _Regexes.Clear();
            return _Regexes.GetOrAdd(key, _ =>
            {
                RegexOptions options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
                try
                {
                    // 7.4.0: the non-backtracking engine runs in time linear in the input, so a pattern cannot backtrack
                    // catastrophically. Patterns it does not support (backreferences, lookarounds, atomic groups,
                    // conditionals; only flat MatchConditions accept them) keep the backtracking engine and the timeout.
                    return new Regex(pattern, options | RegexOptions.NonBacktracking, _RegexTimeout);
                }
                catch (NotSupportedException)
                {
                }
                catch (ArgumentException)
                {
                    return null;
                }
                try
                {
                    return new Regex(pattern, options, _RegexTimeout);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            });
        }

        private static IpAddressMatcher GetCidrMatcher(string value)
        {
            if (_CidrMatchers.Count > MaxCachedEntries) _CidrMatchers.Clear();
            return _CidrMatchers.GetOrAdd(value, v => new IpAddressMatcher(v.Split(',')));
        }

        #endregion
    }
}
