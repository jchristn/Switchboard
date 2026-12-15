#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// A set of HTTP status codes parsed from a list such as <c>200-299,301,404</c>. Immutable and thread-safe.
    /// </summary>
    public class StatusCodeSet
    {
        #region Private-Members

        private readonly List<(int Low, int High)> _Ranges = new List<(int Low, int High)>();

        #endregion

        #region Constructors-and-Factories

        private StatusCodeSet()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a status code list.
        /// </summary>
        /// <param name="text">Comma-separated codes and inclusive ranges; codes must be 100 through 599.</param>
        /// <param name="set">Parsed set.</param>
        /// <param name="error">Error message when invalid.</param>
        /// <returns>True if parsed.</returns>
        public static bool TryParse(string? text, out StatusCodeSet? set, out string? error)
        {
            set = null;
            error = null;
            if (String.IsNullOrWhiteSpace(text))
            {
                error = "Status code list is empty.";
                return false;
            }

            StatusCodeSet ret = new StatusCodeSet();
            foreach (string raw in text.Split(','))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                int dash = part.IndexOf('-');
                int low, high;
                if (dash < 0)
                {
                    if (!TryParseCode(part, out low))
                    {
                        error = "Invalid status code '" + part + "'.";
                        return false;
                    }
                    high = low;
                }
                else
                {
                    if (!TryParseCode(part.Substring(0, dash).Trim(), out low) || !TryParseCode(part.Substring(dash + 1).Trim(), out high))
                    {
                        error = "Invalid status code range '" + part + "'.";
                        return false;
                    }
                    if (high < low)
                    {
                        error = "Status code range '" + part + "' ends before it starts.";
                        return false;
                    }
                }
                ret._Ranges.Add((low, high));
            }

            if (ret._Ranges.Count == 0)
            {
                error = "Status code list is empty.";
                return false;
            }

            set = ret;
            return true;
        }

        /// <summary>
        /// Determine whether a status code is in the set.
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        /// <returns>True if contained.</returns>
        public bool Contains(int statusCode)
        {
            foreach ((int low, int high) in _Ranges)
            {
                if (statusCode >= low && statusCode <= high) return true;
            }
            return false;
        }

        /// <summary>
        /// Determine whether every code in the set lies within an inclusive range (7.4.0).
        /// </summary>
        /// <param name="low">Lowest allowed code.</param>
        /// <param name="high">Highest allowed code.</param>
        /// <returns>True when every range of the set is within low and high.</returns>
        public bool IsWithin(int low, int high)
        {
            foreach ((int l, int h) in _Ranges)
            {
                if (l < low || h > high) return false;
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private static bool TryParseCode(string text, out int code)
        {
            return Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out code) && code >= 100 && code <= 599;
        }

        #endregion
    }
}
