#nullable enable

namespace Switchboard.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;

    /// <summary>
    /// <c>Analytics.ExcludePaths</c> compiled: glob patterns where <c>*</c> matches any run of characters,
    /// matched against the request path without its query string, ignoring case. Replaced as a whole when the
    /// setting changes, so it is safe to read from any thread.
    /// </summary>
    public sealed class AnalyticsPathFilter
    {
        #region Public-Members

        /// <summary>
        /// The patterns.
        /// </summary>
        public IReadOnlyList<string> Patterns { get; }

        #endregion

        #region Private-Members

        private readonly Regex[] _Regexes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Compile a list of globs.
        /// </summary>
        /// <param name="globs">Glob patterns; empty entries are ignored.</param>
        public AnalyticsPathFilter(IEnumerable<string>? globs)
        {
            List<string> patterns = new List<string>();
            List<Regex> regexes = new List<Regex>();
            if (globs != null)
            {
                foreach (string glob in globs)
                {
                    if (String.IsNullOrWhiteSpace(glob)) continue;
                    patterns.Add(glob);
                    regexes.Add(new Regex("^" + Regex.Escape(glob.Trim()).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled));
                }
            }
            Patterns = patterns;
            _Regexes = regexes.ToArray();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a path matches any pattern.
        /// </summary>
        /// <param name="path">Path without query string.</param>
        /// <returns>True when excluded.</returns>
        public bool IsExcluded(string? path)
        {
            if (String.IsNullOrEmpty(path) || _Regexes.Length == 0) return false;
            for (int i = 0; i < _Regexes.Length; i++)
            {
                if (_Regexes[i].IsMatch(path)) return true;
            }
            return false;
        }

        #endregion
    }
}
