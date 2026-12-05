#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Query-string helpers. Stateless and thread-safe.
    /// </summary>
    public static class QueryStringTools
    {
        #region Public-Methods

        /// <summary>
        /// Remove every occurrence of a parameter from a raw query string (without the leading <c>?</c>),
        /// preserving the order and encoding of the remaining parameters. Comparison of the decoded name is
        /// case-sensitive.
        /// </summary>
        /// <param name="query">Raw query string; may be null.</param>
        /// <param name="name">Parameter name; may be null (no change).</param>
        /// <returns>The remaining query string, possibly empty.</returns>
        public static string Remove(string? query, string? name)
        {
            if (String.IsNullOrEmpty(query)) return "";
            if (String.IsNullOrEmpty(name)) return query.TrimStart('?');

            List<string> kept = new List<string>();
            foreach (string pair in query.TrimStart('?').Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string rawName = eq >= 0 ? pair.Substring(0, eq) : pair;
                string decoded;
                try
                {
                    decoded = Uri.UnescapeDataString(rawName.Replace('+', ' '));
                }
                catch (UriFormatException)
                {
                    decoded = rawName;
                }
                if (String.Equals(decoded, name, StringComparison.Ordinal)) continue;
                kept.Add(pair);
            }

            return String.Join("&", kept);
        }

        #endregion
    }
}
