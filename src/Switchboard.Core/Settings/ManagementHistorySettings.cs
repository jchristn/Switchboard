#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Settings for management API history: one record per call on the management listener (caller, route, status,
    /// duration), kept apart from gateway request history. Every field applies at once, without a restart.
    /// </summary>
    public class ManagementHistorySettings
    {
        #region Public-Members

        /// <summary>
        /// The management base path the default <see cref="ExcludePaths"/> are written for. An entry that starts with
        /// it also matches under the configured <c>Management.BasePath</c>, so the defaults follow a changed base path.
        /// </summary>
        public const string DefaultBasePath = "/_sb/v1.0";

        /// <summary>
        /// Most <see cref="ExcludePaths"/> entries; further entries are dropped.
        /// </summary>
        public const int MaxExcludePaths = 64;

        /// <summary>
        /// Largest allowed <see cref="MaxRequestBodySize"/>, in bytes.
        /// </summary>
        public const int MaxRequestBodySizeLimit = 1048576;

        /// <summary>
        /// Default <see cref="ExcludePaths"/>: the analytics routes, the management history routes themselves, and the
        /// liveness and readiness paths, so the dashboard's polling and reading the history do not fill it.
        /// </summary>
        public static readonly IReadOnlyList<string> DefaultExcludePaths = new List<string>
        {
            DefaultBasePath + "/analytics*",
            DefaultBasePath + "/management-history*",
            Constants.LivenessPath,
            Constants.ReadinessPath
        };

        /// <summary>
        /// Record management API calls. Default is true.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Records older than this many days are deleted at the next prune (hourly). 0 keeps records until they are
        /// deleted. Default is 30. Minimum is 0. Maximum is 3650. Values are clamped.
        /// </summary>
        public int RetentionDays
        {
            get => _RetentionDays;
            set => _RetentionDays = Math.Clamp(value, 0, 3650);
        }

        /// <summary>
        /// Request paths that are not recorded: globs matched case-insensitively against the request path without the
        /// query string, where <c>*</c> matches any characters. An entry that starts with <see cref="DefaultBasePath"/>
        /// also matches under the configured <c>Management.BasePath</c>. At most <see cref="MaxExcludePaths"/> entries.
        /// Default is <see cref="DefaultExcludePaths"/>. Null becomes an empty list (nothing excluded).
        /// </summary>
        public List<string> ExcludePaths
        {
            get => _ExcludePaths;
            set => _ExcludePaths = value == null ? new List<string>() : value.Take(MaxExcludePaths).ToList();
        }

        /// <summary>
        /// Store the bodies of <c>POST</c>, <c>PUT</c>, and <c>DELETE</c> requests, with every secret value masked as
        /// <c>"********"</c> (the masking <c>GET /settings</c> uses). Only JSON bodies are stored. Bodies of
        /// <c>/login</c>, <c>/me/password</c>, <c>/users/{id}/password</c>, and the credential routes are never stored.
        /// Response bodies are never stored. Default is false.
        /// </summary>
        public bool CaptureWriteRequestBodies { get; set; } = false;

        /// <summary>
        /// Largest request body stored, in bytes; a larger body is not stored.
        /// Default is 65536. Minimum is 0. Maximum is 1048576. Values are clamped.
        /// </summary>
        public int MaxRequestBodySize
        {
            get => _MaxRequestBodySize;
            set => _MaxRequestBodySize = Math.Clamp(value, 0, MaxRequestBodySizeLimit);
        }

        #endregion

        #region Private-Members

        private int _RetentionDays = 30;
        private int _MaxRequestBodySize = 65536;
        private List<string> _ExcludePaths = new List<string>(DefaultExcludePaths);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ManagementHistorySettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a request path is excluded by <see cref="ExcludePaths"/>.
        /// </summary>
        /// <param name="path">Request path without the query string; may be null.</param>
        /// <param name="basePath">The configured management base path; null or empty for <see cref="DefaultBasePath"/>.</param>
        /// <returns>True when an entry matches the path.</returns>
        public bool IsExcluded(string? path, string? basePath = null)
        {
            if (String.IsNullOrEmpty(path)) return false;
            string configuredBase = String.IsNullOrWhiteSpace(basePath) ? DefaultBasePath : basePath.Trim().TrimEnd('/');
            bool rebased = !String.Equals(configuredBase, DefaultBasePath, StringComparison.OrdinalIgnoreCase);

            List<string> patterns = _ExcludePaths;
            for (int i = 0; i < patterns.Count; i++)
            {
                string pattern = patterns[i];
                if (String.IsNullOrWhiteSpace(pattern)) continue;
                pattern = pattern.Trim();
                if (GlobMatches(pattern, path)) return true;
                if (rebased && pattern.StartsWith(DefaultBasePath, StringComparison.OrdinalIgnoreCase)
                    && GlobMatches(configuredBase + pattern.Substring(DefaultBasePath.Length), path)) return true;
            }

            return false;
        }

        #endregion

        #region Private-Methods

        // '*' matches any run of characters (including none); everything else matches itself, case-insensitively.
        private static bool GlobMatches(string pattern, string text)
        {
            int p = 0;
            int t = 0;
            int star = -1;
            int mark = 0;
            while (t < text.Length)
            {
                if (p < pattern.Length && pattern[p] != '*' && Char.ToUpperInvariant(pattern[p]) == Char.ToUpperInvariant(text[t]))
                {
                    p++;
                    t++;
                }
                else if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    mark = t;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    t = ++mark;
                }
                else
                {
                    return false;
                }
            }

            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        #endregion
    }
}
