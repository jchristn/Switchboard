#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Expands template variables in header rule values, maintenance bodies, and error templates.
    /// Supported variables: <c>{client_ip}</c>, <c>{peer_ip}</c>, <c>{request_id}</c>, <c>{host}</c>,
    /// <c>{scheme}</c>, <c>{method}</c>, <c>{path}</c>, <c>{endpoint}</c>, <c>{origin}</c>, <c>{listener}</c> (the HTTP listener Id), <c>{identity}</c>,
    /// <c>{timestamp}</c> (UTC, ISO 8601), <c>{header:Name}</c>, <c>{query:name}</c>, <c>{cookie:name}</c>,
    /// and <c>{route:name}</c> (also <c>{route.name}</c>). Callers may supply extra variables. Unknown
    /// variables are left unchanged; a variable with no value expands to an empty string. Stateless and
    /// thread-safe.
    /// </summary>
    public static class HeaderTemplate
    {
        #region Public-Methods

        /// <summary>
        /// Expand a template.
        /// </summary>
        /// <param name="template">Template; may be null (returns an empty string).</param>
        /// <param name="facts">Request facts; may be null (request variables expand to empty).</param>
        /// <param name="extra">Additional variables by name (without braces); may be null.</param>
        /// <param name="forHeader">True to remove CR and LF from expanded values, preventing header injection.</param>
        /// <returns>Expanded text; never null.</returns>
        public static string Expand(string? template, RequestFacts? facts, IDictionary<string, string?>? extra = null, bool forHeader = true)
        {
            return Expand(template, facts, extra, forHeader ? (Func<string, string>)StripLineBreaks : null);
        }

        /// <summary>
        /// Expand a template, passing every expanded value through an encoder (7.4.0), for example JSON or HTML escaping
        /// of values inserted into a body. Literal template text is never encoded.
        /// </summary>
        /// <param name="template">Template; may be null (returns an empty string).</param>
        /// <param name="facts">Request facts; may be null (request variables expand to empty).</param>
        /// <param name="extra">Additional variables by name (without braces); may be null. They take precedence over the
        /// built-in variables.</param>
        /// <param name="encode">Encoder applied to each expanded value (never null when called); null inserts values as
        /// they are.</param>
        /// <returns>Expanded text; never null.</returns>
        public static string Expand(string? template, RequestFacts? facts, IDictionary<string, string?>? extra, Func<string, string>? encode)
        {
            if (String.IsNullOrEmpty(template)) return "";
            if (template.IndexOf('{') < 0) return template;

            StringBuilder sb = new StringBuilder(template.Length + 32);
            int i = 0;
            while (i < template.Length)
            {
                char c = template[i];
                if (c == '{')
                {
                    int close = template.IndexOf('}', i + 1);
                    if (close > i + 1)
                    {
                        string name = template.Substring(i + 1, close - i - 1);
                        if (TryResolve(name, facts, extra, out string? value))
                        {
                            string v = value ?? "";
                            if (encode != null) v = encode(v) ?? "";
                            sb.Append(v);
                            i = close + 1;
                            continue;
                        }
                    }
                }
                sb.Append(c);
                i++;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Determine whether a template references only known variables.
        /// </summary>
        /// <param name="template">Template; may be null.</param>
        /// <param name="unknown">The first unknown variable, if any.</param>
        /// <param name="extraNames">Additional variable names the caller supplies; may be null.</param>
        /// <returns>True if every variable is known.</returns>
        public static bool Validate(string? template, out string? unknown, IEnumerable<string>? extraNames = null)
        {
            unknown = null;
            if (String.IsNullOrEmpty(template)) return true;
            HashSet<string> extras = new HashSet<string>(extraNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            int i = 0;
            while (i < template.Length)
            {
                int open = template.IndexOf('{', i);
                if (open < 0) break;
                int close = template.IndexOf('}', open + 1);
                if (close < 0) break;
                string name = template.Substring(open + 1, close - open - 1);
                if (!LooksLikeVariable(name))
                {
                    // Literal text such as a JSON object ("{\"a\":{status}}"); Expand leaves it unchanged, so
                    // resume scanning after this brace to find any variables nested inside it.
                    i = open + 1;
                    continue;
                }
                if (name.Length > 0 && !IsKnown(name) && !extras.Contains(name))
                {
                    unknown = name;
                    return false;
                }
                i = close + 1;
            }
            return true;
        }

        /// <summary>
        /// Determine whether a variable name (without braces) is one of the built-in variables or prefixed forms
        /// (<c>{host}</c>, <c>{header:Name}</c>, <c>{route:name}</c>, ...), as opposed to a bare route parameter name.
        /// </summary>
        /// <param name="name">Variable name; may be null.</param>
        /// <returns>True for a built-in variable.</returns>
        public static bool IsBuiltIn(string? name)
        {
            return !String.IsNullOrEmpty(name) && IsKnown(name);
        }

        /// <summary>
        /// The variable names a template references (without braces), in order, duplicates included. Literal braces that
        /// cannot be variables (JSON objects, for example) are skipped as <see cref="Validate"/> skips them.
        /// </summary>
        /// <param name="template">Template; may be null.</param>
        /// <returns>Names; never null.</returns>
        public static List<string> VariableNames(string? template)
        {
            List<string> names = new List<string>();
            if (String.IsNullOrEmpty(template)) return names;
            int i = 0;
            while (i < template.Length)
            {
                int open = template.IndexOf('{', i);
                if (open < 0) break;
                int close = template.IndexOf('}', open + 1);
                if (close < 0) break;
                string name = template.Substring(open + 1, close - open - 1);
                if (!LooksLikeVariable(name))
                {
                    i = open + 1;
                    continue;
                }
                if (name.Length > 0) names.Add(name);
                i = close + 1;
            }
            return names;
        }

        #endregion

        #region Private-Methods

        private static string StripLineBreaks(string value)
        {
            return value.Replace("\r", "").Replace("\n", "");
        }

        private static bool LooksLikeVariable(string name)
        {
            foreach (char c in name)
            {
                if (c == '{' || c == '"' || Char.IsWhiteSpace(c)) return false;
            }
            return true;
        }

        private static bool IsKnown(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "client_ip":
                case "peer_ip":
                case "request_id":
                case "host":
                case "scheme":
                case "method":
                case "path":
                case "endpoint":
                case "origin":
                case "listener":
                case "identity":
                case "timestamp":
                    return true;
            }
            return HasPrefix(name, out _, out _);
        }

        private static bool HasPrefix(string name, out string prefix, out string arg)
        {
            prefix = "";
            arg = "";
            int sep = name.IndexOf(':');
            if (sep < 0 && name.StartsWith("route.", StringComparison.OrdinalIgnoreCase)) sep = 5;
            if (sep <= 0 || sep == name.Length - 1) return false;
            prefix = name.Substring(0, sep).ToLowerInvariant();
            arg = name.Substring(sep + 1);
            return prefix == "header" || prefix == "query" || prefix == "cookie" || prefix == "route";
        }

        private static bool TryResolve(string name, RequestFacts? facts, IDictionary<string, string?>? extra, out string? value)
        {
            value = null;
            if (extra != null)
            {
                foreach (KeyValuePair<string, string?> kvp in extra)
                {
                    if (String.Equals(kvp.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = kvp.Value;
                        return true;
                    }
                }
            }

            switch (name.ToLowerInvariant())
            {
                case "client_ip": value = facts?.ClientIp; return true;
                case "peer_ip": value = facts?.PeerIp; return true;
                case "request_id": value = facts?.RequestId; return true;
                case "host": value = facts?.Host; return true;
                case "scheme": value = facts?.Scheme; return true;
                case "method": value = facts?.Method; return true;
                case "path": value = facts?.Path; return true;
                case "endpoint": value = facts?.EndpointId; return true;
                case "origin": value = facts?.OriginId; return true;
                case "listener": value = facts?.ListenerId; return true;
                case "identity": value = facts?.Identity; return true;
                case "timestamp": value = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture); return true;
            }

            if (!HasPrefix(name, out string prefix, out string arg)) return false;
            if (facts == null) return true;

            switch (prefix)
            {
                case "header": value = facts.Headers.Get(arg); break;
                case "query": value = facts.Query.Get(arg); break;
                case "cookie": value = facts.Cookies.TryGetValue(arg, out string? c) ? c : null; break;
                case "route": value = facts.RouteParameters.Get(arg); break;
            }
            return true;
        }

        #endregion
    }
}
