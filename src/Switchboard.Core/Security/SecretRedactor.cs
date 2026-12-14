#nullable enable

namespace Switchboard.Core.Security
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Removes credentials from data that is written to logs or stored in request history, so a bearer token, API
    /// key, or session cookie never appears there. Redacted header values become <see cref="Redacted"/>. Thread-safe.
    /// </summary>
    public static class SecretRedactor
    {
        #region Public-Members

        /// <summary>
        /// Replacement written in place of a redacted value.
        /// </summary>
        public const string Redacted = "[redacted]";

        /// <summary>
        /// Header names that always carry credentials, compared case-insensitively.
        /// </summary>
        public static readonly IReadOnlyCollection<string> AlwaysRedactedHeaders = new[]
        {
            "Authorization",
            "Proxy-Authorization",
            "Cookie",
            "Set-Cookie",
            "X-Api-Key"
        };

        #endregion

        #region Private-Members

        private static readonly HashSet<string> _AlwaysRedacted = new HashSet<string>(AlwaysRedactedHeaders, StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a header carries a credential: one of <see cref="AlwaysRedactedHeaders"/>, the API-key header
        /// configured on the endpoint, or the endpoint's forward authentication <c>CacheKeyHeader</c> (7.4.0).
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <param name="endpoint">Endpoint whose API-key header name is also treated as sensitive; may be null.</param>
        /// <returns>True when the header's value must not be logged or stored.</returns>
        public static bool IsSensitiveHeader(string? name, ApiEndpoint? endpoint = null)
        {
            if (String.IsNullOrWhiteSpace(name)) return false;
            string trimmed = name.Trim();
            if (_AlwaysRedacted.Contains(trimmed)) return true;
            string? apiKeyHeader = endpoint?.Authentication?.ApiKey?.HeaderName;
            if (!String.IsNullOrWhiteSpace(apiKeyHeader) && String.Equals(apiKeyHeader, trimmed, StringComparison.OrdinalIgnoreCase)) return true;

            // 7.4.0: the header that keys the forward authentication cache carries the caller's credential.
            Switchboard.Core.Policies.ForwardAuthSettings? forwardAuth = endpoint?.Authentication?.ForwardAuth;
            return forwardAuth != null
                && forwardAuth.Enabled
                && forwardAuth.CacheKeyHeader != null
                && String.Equals(forwardAuth.CacheKeyHeader, trimmed, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Copy headers with credential values replaced by <see cref="Redacted"/>.
        /// </summary>
        /// <param name="headers">Headers; may be null.</param>
        /// <param name="endpoint">Endpoint whose API-key header is also redacted; may be null.</param>
        /// <returns>A new dictionary, or null when headers is null.</returns>
        public static Dictionary<string, string>? RedactHeaders(IDictionary<string, string>? headers, ApiEndpoint? endpoint = null)
        {
            if (headers == null) return null;
            Dictionary<string, string> result = new Dictionary<string, string>(headers.Count, StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kvp in headers)
            {
                result[kvp.Key] = IsSensitiveHeader(kvp.Key, endpoint) ? Redacted : kvp.Value;
            }
            return result;
        }

        /// <summary>
        /// Replace the value of the endpoint's API-key query parameter in a query string with
        /// <see cref="Redacted"/>. Other parameters are kept as they are.
        /// </summary>
        /// <param name="query">Query string, with or without a leading '?'; may be null.</param>
        /// <param name="endpoint">Endpoint whose <c>Authentication.ApiKey.QueryParameter</c> is redacted; may be null.</param>
        /// <returns>The query string with the key removed, or the input when there is nothing to redact.</returns>
        public static string? RedactQuery(string? query, ApiEndpoint? endpoint)
        {
            string? parameter = endpoint?.Authentication?.ApiKey?.QueryParameter;
            if (String.IsNullOrEmpty(query) || String.IsNullOrWhiteSpace(parameter)) return query;
            parameter = parameter.Trim();

            bool leadingMark = query.StartsWith("?", StringComparison.Ordinal);
            string body = leadingMark ? query.Substring(1) : query;
            string[] pairs = body.Split('&');
            bool changed = false;
            for (int i = 0; i < pairs.Length; i++)
            {
                int eq = pairs[i].IndexOf('=');
                string rawName = eq < 0 ? pairs[i] : pairs[i].Substring(0, eq);
                string name;
                try
                {
                    name = Uri.UnescapeDataString(rawName.Replace('+', ' '));
                }
                catch (UriFormatException)
                {
                    name = rawName;
                }
                if (eq >= 0 && String.Equals(name, parameter, StringComparison.OrdinalIgnoreCase))
                {
                    pairs[i] = rawName + "=" + Redacted;
                    changed = true;
                }
            }
            if (!changed) return query;
            return (leadingMark ? "?" : "") + String.Join("&", pairs);
        }

        /// <summary>
        /// Redact the endpoint's API-key query parameter in a URL or path with a query string.
        /// </summary>
        /// <param name="url">URL or path; may be null.</param>
        /// <param name="endpoint">Endpoint whose API-key query parameter is redacted; may be null.</param>
        /// <returns>The URL with the key removed, or the input when there is nothing to redact.</returns>
        public static string? RedactUrl(string? url, ApiEndpoint? endpoint)
        {
            if (String.IsNullOrEmpty(url)) return url;
            int q = url.IndexOf('?');
            if (q < 0) return url;
            return url.Substring(0, q) + RedactQuery(url.Substring(q), endpoint);
        }

        /// <summary>
        /// A short, stable fingerprint of a secret for logs: the first 12 hex characters of its SHA-256 hash,
        /// prefixed with <c>sha256:</c>. The secret cannot be recovered from it, but two log lines about the same
        /// key can be matched.
        /// </summary>
        /// <param name="value">Secret value; may be null.</param>
        /// <returns>The fingerprint, or <see cref="Redacted"/> when the value is null or empty.</returns>
        public static string Fingerprint(string? value)
        {
            if (String.IsNullOrEmpty(value)) return Redacted;
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            return "sha256:" + Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
        }

        #endregion
    }
}
