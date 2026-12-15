#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Renders the responses Switchboard answers with itself for endpoint actions and response rules (7.4.0): bodies,
    /// header values, redirect locations, and forward paths, from templates. Every expanded value is escaped for where it
    /// lands: JSON string escaping in a JSON body, HTML entities in an HTML or XML body, control characters removed from a
    /// header value, and percent-encoding in a URL, by URL part. Literal template text is never changed. Stateless and
    /// thread-safe.
    /// </summary>
    public static class StaticResponseRenderer
    {
        #region Public-Members

        /// <summary>
        /// The variable every endpoint action and response rule template may use in addition to the request variables:
        /// <c>{status}</c>, the status being answered (a response rule's is the origin's status).
        /// </summary>
        public const string StatusVariable = "status";

        #endregion

        #region Private-Members

        private static readonly Regex _AuthorityPattern = new Regex(
            @"^(\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9._\-]+)(:[0-9]{1,5})?$",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

        private static readonly Regex _RouteParameterName = new Regex(
            "^[A-Za-z_][A-Za-z0-9_]*$",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

        // RFC 3986 characters kept as they are in each URL part; everything else is percent-encoded as UTF-8 bytes. A
        // '%' is kept only when it starts a valid escape.
        private const string Unreserved = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~";
        private const string PathKeep = Unreserved + "!$&'()*+,;=:@/";
        private const string QueryValueKeep = Unreserved + "!$'()*,;:@/?";
        private const string RawQueryKeep = Unreserved + "!$&'()*+,;=:@/?";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The template variables a request offers in addition to the built-in ones: every route parameter of the matched
        /// route by its bare name (<c>{rest}</c> for <c>/docs/{*rest}</c>), unless the name is a built-in variable, plus
        /// <c>{status}</c> when a status is given. Route parameter values are the raw (still percent-encoded) path text.
        /// </summary>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="statusCode">The status being answered; zero or less leaves <c>{status}</c> out.</param>
        /// <returns>Variables; never null.</returns>
        public static Dictionary<string, string?> Variables(RequestFacts? facts, int statusCode)
        {
            Dictionary<string, string?> vars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (facts != null)
            {
                foreach (string? key in facts.RouteParameters.AllKeys)
                {
                    if (String.IsNullOrEmpty(key) || HeaderTemplate.IsBuiltIn(key)) continue;
                    vars[key] = facts.RouteParameters.Get(key);
                }
            }
            if (statusCode > 0) vars[StatusVariable] = statusCode.ToString(CultureInfo.InvariantCulture);
            return vars;
        }

        /// <summary>
        /// Render a body template for a content type: values are JSON-escaped for a content type containing <c>json</c>,
        /// HTML-encoded for one containing <c>html</c> or <c>xml</c>, and inserted as they are otherwise.
        /// </summary>
        /// <param name="template">Body template; null renders an empty body.</param>
        /// <param name="contentType">Content type; may be null (values inserted as they are).</param>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="variables">Additional variables (<see cref="Variables"/>); may be null.</param>
        /// <returns>Body text; never null.</returns>
        public static string RenderBody(string? template, string? contentType, RequestFacts? facts, IDictionary<string, string?>? variables)
        {
            return HeaderTemplate.Expand(template, facts, variables, BodyEncoder(contentType));
        }

        /// <summary>
        /// The value encoder a body of a content type uses (see <see cref="RenderBody"/>); null inserts values unchanged.
        /// </summary>
        /// <param name="contentType">Content type; may be null.</param>
        /// <returns>Encoder, or null.</returns>
        public static Func<string, string>? BodyEncoder(string? contentType)
        {
            if (String.IsNullOrEmpty(contentType)) return null;
            if (contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0) return EncodeJsonString;
            if (contentType.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0
                || contentType.IndexOf("xml", StringComparison.OrdinalIgnoreCase) >= 0)
                return EncodeHtml;
            return null;
        }

        /// <summary>
        /// Render a header value template: control characters (CR and LF included) are removed from the expanded values,
        /// so a value can never start another header.
        /// </summary>
        /// <param name="template">Value template; may be null.</param>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="variables">Additional variables; may be null.</param>
        /// <returns>Header value; never null.</returns>
        public static string RenderHeaderValue(string? template, RequestFacts? facts, IDictionary<string, string?>? variables)
        {
            return StripControl(HeaderTemplate.Expand(template, facts, variables, StripControl));
        }

        /// <summary>
        /// Build a redirect location from a <see cref="RedirectResponse"/>. The template must be an absolute <c>http://</c>
        /// or <c>https://</c> URL (or <c>{scheme}://</c>), or a path starting with one <c>/</c>. Values are percent-encoded
        /// for the URL part they land in (path, query, or fragment; a <c>%</c> that starts a valid escape is kept), so they
        /// cannot add a query or fragment, a line break, or a host. Values in the host part of an absolute URL must expand to
        /// a host name or address with an optional port, or the location is refused. A relative location that expands to
        /// start with <c>//</c> is reduced to one <c>/</c>, so it can never become protocol-relative (an open redirect). With
        /// <see cref="RedirectResponse.PreserveQuery"/> the request's raw query string is appended.
        /// </summary>
        /// <param name="redirect">Redirect settings.</param>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="rawQuery">The request's raw query string, without <c>?</c>; may be null.</param>
        /// <param name="variables">Additional variables; may be null.</param>
        /// <param name="location">The location, or null when it cannot be built.</param>
        /// <param name="error">Why the location cannot be built; null on success.</param>
        /// <returns>True when built.</returns>
        /// <exception cref="ArgumentNullException">Thrown when redirect is null.</exception>
        public static bool TryBuildLocation(RedirectResponse redirect, RequestFacts? facts, string? rawQuery, IDictionary<string, string?>? variables, out string? location, out string? error)
        {
            ArgumentNullException.ThrowIfNull(redirect);
            location = null;
            error = ValidateLocationTemplate(redirect.Location);
            if (error != null) return false;

            string template = redirect.Location;
            StringBuilder sb = new StringBuilder(template.Length + 64);
            string remainder;
            bool absolute;
            if (TryStripScheme(template, facts, out string? scheme, out string? afterScheme))
            {
                absolute = true;
                if (scheme == null)
                {
                    error = "The request scheme is neither http nor https.";
                    return false;
                }

                int authorityEnd = IndexOfAnyOutsideBraces(afterScheme!, "/?#", 0);
                string authorityTemplate = authorityEnd < 0 ? afterScheme! : afterScheme!.Substring(0, authorityEnd);
                remainder = authorityEnd < 0 ? "" : afterScheme!.Substring(authorityEnd);
                string authority = HeaderTemplate.Expand(authorityTemplate, facts, variables, StripControl);
                if (!_AuthorityPattern.IsMatch(authority))
                {
                    error = "The location's host part does not expand to a host name or address.";
                    return false;
                }
                sb.Append(scheme).Append("://").Append(authority);
            }
            else
            {
                absolute = false;
                remainder = template;
            }

            AppendPathQueryFragment(sb, remainder, facts, variables, redirect.PreserveQuery ? rawQuery : null, !absolute);
            location = sb.ToString();
            if (!IsSafeUrlText(location))
            {
                location = null;
                error = "The location contains characters that cannot be sent.";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Build the path and query a response rule forwards to (<see cref="ResponseRuleForward.Path"/>): values are
        /// percent-encoded as in <see cref="TryBuildLocation"/>, a result that starts with <c>//</c> is reduced to one
        /// <c>/</c>, and the request's raw query string is appended unless the template has its own <c>?</c>.
        /// </summary>
        /// <param name="template">Path template; must start with one <c>/</c>.</param>
        /// <param name="facts">Request facts; may be null.</param>
        /// <param name="rawQuery">The request's raw query string, without <c>?</c>; may be null.</param>
        /// <param name="variables">Additional variables; may be null.</param>
        /// <param name="pathAndQuery">The path and query, or null when the template is not valid.</param>
        /// <returns>True when built.</returns>
        public static bool TryBuildPath(string? template, RequestFacts? facts, string? rawQuery, IDictionary<string, string?>? variables, out string? pathAndQuery)
        {
            pathAndQuery = null;
            if (ValidatePathTemplate(template) != null) return false;
            StringBuilder sb = new StringBuilder(template!.Length + 64);
            bool ownQuery = IndexOfAnyOutsideBraces(template, "?", 0) >= 0;
            AppendPathQueryFragment(sb, template, facts, variables, ownQuery ? null : rawQuery, true);
            string built = sb.ToString();
            if (!IsSafeUrlText(built)) return false;
            pathAndQuery = built;
            return true;
        }

        /// <summary>
        /// Check a redirect location template: an absolute <c>http://</c>, <c>https://</c>, or <c>{scheme}://</c> URL with a
        /// host part, or a path that starts with one <c>/</c> (not <c>//</c> or <c>/\</c>); no whitespace or control
        /// characters.
        /// </summary>
        /// <param name="template">Template; may be null.</param>
        /// <returns>An error message, or null when valid.</returns>
        public static string? ValidateLocationTemplate(string? template)
        {
            if (String.IsNullOrWhiteSpace(template)) return "Location is required.";
            if (HasWhitespaceOrControl(template)) return "Location must not contain spaces, tabs, or line breaks.";
            if (TryStripScheme(template, null, out _, out string? afterScheme))
            {
                int authorityEnd = IndexOfAnyOutsideBraces(afterScheme!, "/?#", 0);
                string authority = authorityEnd < 0 ? afterScheme! : afterScheme!.Substring(0, authorityEnd);
                if (authority.Length == 0) return "Location '" + template + "' has no host.";
                if (authority.IndexOf('@') >= 0) return "Location '" + template + "' must not contain user information ('@' in the host part).";
                if (authority.IndexOf('\\') >= 0) return "Location '" + template + "' has a backslash in the host part.";
                return null;
            }
            if (template.Contains("://", StringComparison.Ordinal) && !template.StartsWith("/", StringComparison.Ordinal))
                return "Location '" + template + "' must use http, https, or {scheme}.";
            return ValidatePathTemplate(template, "Location");
        }

        /// <summary>
        /// Check a path template (a forward path, or a relative location): it starts with one <c>/</c>, not <c>//</c> or
        /// <c>/\</c>, and has no whitespace or control characters.
        /// </summary>
        /// <param name="template">Template; may be null.</param>
        /// <param name="field">Field name used in the message. Default is <c>Path</c>.</param>
        /// <returns>An error message, or null when valid.</returns>
        public static string? ValidatePathTemplate(string? template, string field = "Path")
        {
            if (String.IsNullOrWhiteSpace(template)) return field + " is required.";
            if (HasWhitespaceOrControl(template)) return field + " must not contain spaces, tabs, or line breaks.";
            if (!template.StartsWith("/", StringComparison.Ordinal))
                return field + " '" + template + "' must be an absolute http or https URL or start with '/'.";
            if (template.StartsWith("//", StringComparison.Ordinal) || template.StartsWith("/\\", StringComparison.Ordinal))
                return field + " '" + template + "' must not start with '//' or '/\\' (a protocol-relative URL).";
            return null;
        }

        /// <summary>
        /// Check the variables of an endpoint action or response rule template: each must be a built-in variable
        /// (<see cref="HeaderTemplate"/>), <c>{status}</c>, or a bare route parameter name (letters, digits, and <c>_</c>,
        /// not starting with a digit).
        /// </summary>
        /// <param name="template">Template; may be null.</param>
        /// <param name="unknown">The first variable that is none of these, if any.</param>
        /// <returns>True when every variable is acceptable.</returns>
        public static bool ValidateTemplate(string? template, out string? unknown)
        {
            unknown = null;
            foreach (string name in HeaderTemplate.VariableNames(template))
            {
                if (HeaderTemplate.IsBuiltIn(name)) continue;
                if (String.Equals(name, StatusVariable, StringComparison.OrdinalIgnoreCase)) continue;
                if (_RouteParameterName.IsMatch(name)) continue;
                unknown = name;
                return false;
            }
            return true;
        }

        /// <summary>
        /// The bare route parameter names a template uses (variables that are neither built-in nor <c>{status}</c>).
        /// </summary>
        /// <param name="template">Template; may be null.</param>
        /// <returns>Names; never null.</returns>
        public static List<string> RouteParameterNames(string? template)
        {
            List<string> names = new List<string>();
            foreach (string name in HeaderTemplate.VariableNames(template))
            {
                if (HeaderTemplate.IsBuiltIn(name)) continue;
                if (String.Equals(name, StatusVariable, StringComparison.OrdinalIgnoreCase)) continue;
                if (_RouteParameterName.IsMatch(name)) names.Add(name);
            }
            return names;
        }

        /// <summary>
        /// Escape a value for the inside of a JSON string (without the quotes). Non-ASCII and HTML-sensitive characters
        /// are written as <c>\uXXXX</c>.
        /// </summary>
        /// <param name="value">Value; may be null (empty result).</param>
        /// <returns>Escaped text; never null.</returns>
        public static string EncodeJsonString(string? value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            string encoded = JsonSerializer.Serialize(value);
            return encoded.Substring(1, encoded.Length - 2);
        }

        /// <summary>
        /// Encode a value for HTML or XML text or attribute values (<c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, quotes).
        /// </summary>
        /// <param name="value">Value; may be null (empty result).</param>
        /// <returns>Encoded text; never null.</returns>
        public static string EncodeHtml(string? value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            return WebUtility.HtmlEncode(value);
        }

        /// <summary>
        /// Remove control characters (U+0000 to U+001F except tab, and U+007F) from a value.
        /// </summary>
        /// <param name="value">Value; may be null (empty result).</param>
        /// <returns>Cleaned text; never null.</returns>
        public static string StripControl(string? value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            StringBuilder? sb = null;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool control = (c < 0x20 && c != '\t') || c == 0x7F;
                if (control)
                {
                    sb ??= new StringBuilder(value, 0, i, value.Length);
                    continue;
                }
                sb?.Append(c);
            }
            return sb?.ToString() ?? value;
        }

        /// <summary>
        /// Percent-encode a value for a URL path: unreserved characters, sub-delimiters, <c>:</c>, <c>@</c>, and <c>/</c> are
        /// kept, as is a <c>%</c> that starts a valid escape; everything else (<c>?</c>, <c>#</c>, <c>\</c>, spaces, control
        /// and non-ASCII characters) is encoded as UTF-8.
        /// </summary>
        /// <param name="value">Value; may be null (empty result).</param>
        /// <returns>Encoded text; never null.</returns>
        public static string EncodePath(string? value)
        {
            return Encode(value, PathKeep);
        }

        /// <summary>
        /// Percent-encode a value for a URL query or fragment: as <see cref="EncodePath"/> but <c>?</c> is kept and
        /// <c>&amp;</c>, <c>=</c>, <c>+</c>, and <c>#</c> are encoded, so a value stays one query value.
        /// </summary>
        /// <param name="value">Value; may be null (empty result).</param>
        /// <returns>Encoded text; never null.</returns>
        public static string EncodeQueryValue(string? value)
        {
            return Encode(value, QueryValueKeep);
        }

        #endregion

        #region Private-Methods

        private static void AppendPathQueryFragment(StringBuilder sb, string template, RequestFacts? facts, IDictionary<string, string?>? variables, string? rawQuery, bool relative)
        {
            int queryStart = IndexOfAnyOutsideBraces(template, "?#", 0);
            string pathTemplate = queryStart < 0 ? template : template.Substring(0, queryStart);
            string? queryTemplate = null;
            string? fragmentTemplate = null;
            if (queryStart >= 0)
            {
                if (template[queryStart] == '?')
                {
                    int fragmentStart = IndexOfAnyOutsideBraces(template, "#", queryStart + 1);
                    queryTemplate = fragmentStart < 0 ? template.Substring(queryStart + 1) : template.Substring(queryStart + 1, fragmentStart - queryStart - 1);
                    if (fragmentStart >= 0) fragmentTemplate = template.Substring(fragmentStart + 1);
                }
                else
                {
                    fragmentTemplate = template.Substring(queryStart + 1);
                }
            }

            string path = HeaderTemplate.Expand(pathTemplate, facts, variables, EncodePath);
            if (relative)
            {
                // A value such as "/evil.example" after a leading "/" would make "//evil.example", a protocol-relative URL
                // that browsers follow to another host. Backslashes are always encoded, so only slashes need collapsing.
                int slashes = 0;
                while (slashes < path.Length && path[slashes] == '/') slashes++;
                if (slashes > 1) path = path.Substring(slashes - 1);
                if (path.Length == 0) path = "/";
            }
            sb.Append(path);

            string? query = queryTemplate == null ? null : HeaderTemplate.Expand(queryTemplate, facts, variables, EncodeQueryValue);
            if (!String.IsNullOrEmpty(rawQuery))
            {
                string preserved = Encode(rawQuery.TrimStart('?'), RawQueryKeep);
                if (preserved.Length > 0) query = String.IsNullOrEmpty(query) ? preserved : query + "&" + preserved;
            }
            if (query != null) sb.Append('?').Append(query);
            if (fragmentTemplate != null) sb.Append('#').Append(HeaderTemplate.Expand(fragmentTemplate, facts, variables, EncodeQueryValue));
        }

        private static bool TryStripScheme(string template, RequestFacts? facts, out string? scheme, out string? afterScheme)
        {
            scheme = null;
            afterScheme = null;
            if (template.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                scheme = "https";
                afterScheme = template.Substring(8);
                return true;
            }
            if (template.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                scheme = "http";
                afterScheme = template.Substring(7);
                return true;
            }
            if (template.StartsWith("{scheme}://", StringComparison.OrdinalIgnoreCase))
            {
                string? requestScheme = facts?.Scheme;
                if (facts == null) scheme = "http";
                else if (String.Equals(requestScheme, "https", StringComparison.OrdinalIgnoreCase)) scheme = "https";
                else if (String.Equals(requestScheme, "http", StringComparison.OrdinalIgnoreCase)) scheme = "http";
                afterScheme = template.Substring(11);
                return true;
            }
            return false;
        }

        // The first of the characters outside a {variable}, from a start index; -1 when none.
        private static int IndexOfAnyOutsideBraces(string text, string chars, int start)
        {
            int i = start;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '{')
                {
                    int close = text.IndexOf('}', i + 1);
                    if (close > i)
                    {
                        i = close + 1;
                        continue;
                    }
                }
                if (chars.IndexOf(c) >= 0) return i;
                i++;
            }
            return -1;
        }

        private static string Encode(string? value, string keep)
        {
            if (String.IsNullOrEmpty(value)) return "";
            StringBuilder sb = new StringBuilder(value.Length + 16);
            byte[] one = new byte[4];
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < 0x80 && keep.IndexOf(c) >= 0)
                {
                    sb.Append(c);
                    continue;
                }
                if (c == '%' && i + 2 < value.Length && Uri.IsHexDigit(value[i + 1]) && Uri.IsHexDigit(value[i + 2]))
                {
                    sb.Append(c);
                    continue;
                }

                int length;
                if (Char.IsHighSurrogate(c) && i + 1 < value.Length && Char.IsLowSurrogate(value[i + 1]))
                {
                    length = Encoding.UTF8.GetBytes(value, i, 2, one, 0);
                    i++;
                }
                else if (Char.IsSurrogate(c))
                {
                    // A lone surrogate cannot be encoded as UTF-8; it is dropped.
                    continue;
                }
                else
                {
                    length = Encoding.UTF8.GetBytes(value, i, 1, one, 0);
                }
                for (int b = 0; b < length; b++)
                    sb.Append('%').Append(one[b].ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static bool HasWhitespaceOrControl(string value)
        {
            foreach (char c in value)
            {
                if (c <= 0x20 || c == 0x7F) return true;
            }
            return false;
        }

        // Every character of a built URL is printable ASCII.
        private static bool IsSafeUrlText(string value)
        {
            foreach (char c in value)
            {
                if (c <= 0x20 || c >= 0x7F) return false;
            }
            return true;
        }

        #endregion
    }
}
