#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Parsed request history status filter. The grammar matches the dashboard's status filter: comma-separated
    /// terms, each one of
    /// <list type="bullet">
    /// <item><description>an exact code (<c>200</c>);</description></item>
    /// <item><description>an inclusive range (<c>403-429</c>);</description></item>
    /// <item><description>a class (<c>4xx</c>, 1xx to 5xx);</description></item>
    /// <item><description>a comparison (<c>&gt;=200</c>, <c>&gt;200</c>, <c>&lt;=299</c>, <c>&lt;300</c>); all
    /// comparisons AND together into one range;</description></item>
    /// <item><description>an exclusion (<c>!2xx</c>, <c>!404</c>, <c>!500-599</c>).</description></item>
    /// </list>
    /// A code matches when it matches any exact, range, or class term or the comparison range (or there are no such
    /// terms), and matches no exclusion. Codes have one to three digits. Immutable and thread-safe once parsed.
    /// </summary>
    public class StatusCodeFilter
    {
        #region Public-Members

        /// <summary>
        /// Positive terms; a code must match at least one when the list is not empty. Never null.
        /// </summary>
        public IReadOnlyList<StatusCodeRange> Alternatives
        {
            get
            {
                return _Alternatives;
            }
        }

        /// <summary>
        /// Exclusion terms; a code must match none. Never null.
        /// </summary>
        public IReadOnlyList<StatusCodeRange> Exclusions
        {
            get
            {
                return _Exclusions;
            }
        }

        /// <summary>
        /// Whether the filter matches every status code (an empty expression).
        /// </summary>
        public bool MatchesAll
        {
            get
            {
                return _Alternatives.Count == 0 && _Exclusions.Count == 0;
            }
        }

        #endregion

        #region Private-Members

        private static readonly Regex _Code = new Regex(@"^\d{1,3}$", RegexOptions.Compiled);
        private static readonly Regex _Range = new Regex(@"^(\d{1,3})\s*-\s*(\d{1,3})$", RegexOptions.Compiled);
        private static readonly Regex _Class = new Regex(@"^([1-5])xx$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex _Compare = new Regex(@"^(>=|<=|>|<)\s*(\d{1,3})$", RegexOptions.Compiled);

        private readonly List<StatusCodeRange> _Alternatives = new List<StatusCodeRange>();
        private readonly List<StatusCodeRange> _Exclusions = new List<StatusCodeRange>();

        #endregion

        #region Constructors-and-Factories

        private StatusCodeFilter()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a status filter expression.
        /// </summary>
        /// <param name="text">Expression. Null, empty, or whitespace matches every status code.</param>
        /// <param name="filter">Parsed filter, or null when the expression is invalid.</param>
        /// <param name="invalidTerm">The first invalid term, or null on success.</param>
        /// <returns>True when the expression is valid.</returns>
        public static bool TryParse(string? text, out StatusCodeFilter? filter, out string? invalidTerm)
        {
            filter = null;
            invalidTerm = null;
            StatusCodeFilter parsed = new StatusCodeFilter();
            if (String.IsNullOrWhiteSpace(text))
            {
                filter = parsed;
                return true;
            }

            int lower = Int32.MinValue;
            int upper = Int32.MaxValue;
            bool hasComparison = false;

            foreach (string raw in text.Split(','))
            {
                string term = raw.Trim();
                if (term.Length == 0) continue;

                if (term.StartsWith("!", StringComparison.Ordinal))
                {
                    StatusCodeRange? excluded = ParsePositive(term.Substring(1).Trim());
                    if (excluded == null)
                    {
                        invalidTerm = term;
                        return false;
                    }
                    parsed._Exclusions.Add(excluded);
                    continue;
                }

                Match compare = _Compare.Match(term);
                if (compare.Success)
                {
                    hasComparison = true;
                    int n = Int32.Parse(compare.Groups[2].Value, CultureInfo.InvariantCulture);
                    switch (compare.Groups[1].Value)
                    {
                        case ">=": lower = Math.Max(lower, n); break;
                        case ">": lower = Math.Max(lower, n + 1); break;
                        case "<=": upper = Math.Min(upper, n); break;
                        default: upper = Math.Min(upper, n - 1); break;
                    }
                    continue;
                }

                StatusCodeRange? positive = ParsePositive(term);
                if (positive == null)
                {
                    invalidTerm = term;
                    return false;
                }
                parsed._Alternatives.Add(positive);
            }

            if (hasComparison) parsed._Alternatives.Add(new StatusCodeRange(lower, upper));

            filter = parsed;
            return true;
        }

        /// <summary>
        /// Whether a status code matches the filter.
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        /// <returns>True when the code matches.</returns>
        public bool Matches(int statusCode)
        {
            if (_Alternatives.Count > 0)
            {
                bool any = false;
                foreach (StatusCodeRange range in _Alternatives)
                {
                    if (range.Contains(statusCode))
                    {
                        any = true;
                        break;
                    }
                }
                if (!any) return false;
            }

            foreach (StatusCodeRange range in _Exclusions)
            {
                if (range.Contains(statusCode)) return false;
            }

            return true;
        }

        #endregion

        #region Private-Methods

        private static StatusCodeRange? ParsePositive(string term)
        {
            if (_Code.IsMatch(term))
            {
                int n = Int32.Parse(term, CultureInfo.InvariantCulture);
                return new StatusCodeRange(n, n);
            }

            Match range = _Range.Match(term);
            if (range.Success)
            {
                int a = Int32.Parse(range.Groups[1].Value, CultureInfo.InvariantCulture);
                int b = Int32.Parse(range.Groups[2].Value, CultureInfo.InvariantCulture);
                return new StatusCodeRange(Math.Min(a, b), Math.Max(a, b));
            }

            Match cls = _Class.Match(term);
            if (cls.Success)
            {
                int low = Int32.Parse(cls.Groups[1].Value, CultureInfo.InvariantCulture) * 100;
                return new StatusCodeRange(low, low + 99);
            }

            return null;
        }

        #endregion
    }
}
