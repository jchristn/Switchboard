#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Evaluates route match conditions against a request. Compiled regular expressions are cached.
    /// Thread-safe.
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
        private static readonly ConcurrentDictionary<string, Regex?> _Regexes = new ConcurrentDictionary<string, Regex?>(StringComparer.Ordinal);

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
                default:
                    return false;
            }
        }

        /// <summary>
        /// Determine whether a regular expression is valid.
        /// </summary>
        /// <param name="pattern">Pattern; may be null.</param>
        /// <param name="error">Error message when invalid.</param>
        /// <returns>True if valid.</returns>
        public static bool IsValidRegex(string? pattern, out string? error)
        {
            error = null;
            if (pattern == null)
            {
                error = "Regex value is required.";
                return false;
            }
            try
            {
                _ = new Regex(pattern, RegexOptions.None, _RegexTimeout);
                return true;
            }
            catch (ArgumentException e)
            {
                error = e.Message;
                return false;
            }
        }

        #endregion

        #region Private-Methods

        private static Regex? GetRegex(string pattern, bool ignoreCase)
        {
            string key = (ignoreCase ? "i:" : "s:") + pattern;
            if (_Regexes.Count > 4096) _Regexes.Clear();
            return _Regexes.GetOrAdd(key, _ =>
            {
                try
                {
                    RegexOptions options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
                    return new Regex(pattern, options, _RegexTimeout);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            });
        }

        #endregion
    }
}
