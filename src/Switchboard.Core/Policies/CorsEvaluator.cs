#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;

    /// <summary>
    /// Evaluates a CORS policy: answers preflight requests and decorates actual responses. Stateless and
    /// thread-safe.
    /// </summary>
    public static class CorsEvaluator
    {
        #region Public-Methods

        /// <summary>
        /// Determine whether a request is a CORS preflight: an <c>OPTIONS</c> request carrying both
        /// <c>Origin</c> and <c>Access-Control-Request-Method</c>.
        /// </summary>
        /// <param name="method">Request method.</param>
        /// <param name="headers">Request headers; may be null.</param>
        /// <returns>True for a preflight.</returns>
        public static bool IsPreflight(string? method, NameValueCollection? headers)
        {
            if (!String.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase)) return false;
            if (headers == null) return false;
            return !String.IsNullOrEmpty(headers.Get("origin")) && !String.IsNullOrEmpty(headers.Get("access-control-request-method"));
        }

        /// <summary>
        /// Determine whether an origin is permitted by a policy.
        /// </summary>
        /// <param name="policy">Policy; null or disabled permits nothing.</param>
        /// <param name="origin">Value of the request's <c>Origin</c> header; may be null.</param>
        /// <returns>True if permitted.</returns>
        public static bool IsOriginAllowed(CorsPolicy? policy, string? origin)
        {
            if (policy == null || !policy.Enabled) return false;
            if (String.IsNullOrWhiteSpace(origin)) return false;
            string o = origin.Trim();

            foreach (string allowed in policy.AllowedOrigins)
            {
                if (String.IsNullOrWhiteSpace(allowed)) continue;
                string a = allowed.Trim().TrimEnd('/');
                if (a == "*") return true;

                int star = a.IndexOf("*.", StringComparison.Ordinal);
                if (star > 0 && a.IndexOf('*', star + 1) < 0)
                {
                    string prefix = a.Substring(0, star);
                    string suffix = a.Substring(star + 1);
                    if (o.Length > prefix.Length + suffix.Length
                        && o.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && o.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        string middle = o.Substring(prefix.Length, o.Length - prefix.Length - suffix.Length);
                        if (middle.Length > 0 && middle.IndexOf('/') < 0 && middle.IndexOf(':') < 0) return true;
                    }
                    continue;
                }

                if (String.Equals(a, o, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// Build the headers for a preflight response. Returns only <c>Vary</c> when the origin is not permitted,
        /// so the browser blocks the request.
        /// </summary>
        /// <param name="policy">Policy; may be null.</param>
        /// <param name="requestHeaders">Preflight request headers; may be null.</param>
        /// <returns>Response headers; never null.</returns>
        public static NameValueCollection BuildPreflightHeaders(CorsPolicy? policy, NameValueCollection? requestHeaders)
        {
            NameValueCollection ret = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            ret.Add("Vary", "Origin, Access-Control-Request-Method, Access-Control-Request-Headers");

            string? origin = requestHeaders?.Get("origin");
            if (policy == null || !IsOriginAllowed(policy, origin)) return ret;

            ret.Add("Access-Control-Allow-Origin", AllowOriginValue(policy, origin!));

            string? requestedMethod = requestHeaders?.Get("access-control-request-method");
            if (policy.AllowedMethods.Any(m => m == "*"))
                ret.Add("Access-Control-Allow-Methods", String.IsNullOrEmpty(requestedMethod) ? "*" : requestedMethod.Trim().ToUpperInvariant());
            else if (policy.AllowedMethods.Count > 0)
                ret.Add("Access-Control-Allow-Methods", String.Join(", ", policy.AllowedMethods.Select(m => m.Trim().ToUpperInvariant())));

            string? requestedHeaders = requestHeaders?.Get("access-control-request-headers");
            if (policy.AllowedHeaders.Any(h => h == "*"))
            {
                if (!String.IsNullOrWhiteSpace(requestedHeaders)) ret.Add("Access-Control-Allow-Headers", requestedHeaders.Trim());
            }
            else if (policy.AllowedHeaders.Count > 0)
            {
                ret.Add("Access-Control-Allow-Headers", String.Join(", ", policy.AllowedHeaders.Select(h => h.Trim())));
            }

            if (policy.AllowCredentials) ret.Add("Access-Control-Allow-Credentials", "true");
            if (policy.MaxAgeSeconds > 0) ret.Add("Access-Control-Max-Age", policy.MaxAgeSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

            return ret;
        }

        /// <summary>
        /// Add CORS headers to an actual (non-preflight) response. When the policy is enabled, any CORS headers
        /// from the origin are replaced; when it is disabled, the headers are left untouched.
        /// </summary>
        /// <param name="policy">Policy; may be null.</param>
        /// <param name="requestOrigin">Request <c>Origin</c> header; may be null.</param>
        /// <param name="responseHeaders">Response headers to modify.</param>
        /// <returns>True if CORS headers were added.</returns>
        /// <exception cref="ArgumentNullException">Thrown when responseHeaders is null.</exception>
        public static bool ApplyToResponse(CorsPolicy? policy, string? requestOrigin, NameValueCollection responseHeaders)
        {
            ArgumentNullException.ThrowIfNull(responseHeaders);
            if (policy == null || !policy.Enabled) return false;

            responseHeaders.Remove("Access-Control-Allow-Origin");
            responseHeaders.Remove("Access-Control-Allow-Credentials");
            responseHeaders.Remove("Access-Control-Expose-Headers");
            AppendVary(responseHeaders, "Origin");

            if (!IsOriginAllowed(policy, requestOrigin)) return false;

            responseHeaders.Add("Access-Control-Allow-Origin", AllowOriginValue(policy, requestOrigin!));
            if (policy.AllowCredentials) responseHeaders.Add("Access-Control-Allow-Credentials", "true");
            if (policy.ExposedHeaders.Count > 0) responseHeaders.Add("Access-Control-Expose-Headers", String.Join(", ", policy.ExposedHeaders.Select(h => h.Trim())));
            return true;
        }

        /// <summary>
        /// Validate a policy.
        /// </summary>
        /// <param name="policy">Policy; null is valid.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> Validate(CorsPolicy? policy)
        {
            List<string> errors = new List<string>();
            if (policy == null) return errors;

            if (policy.AllowCredentials && policy.AllowedOrigins.Any(o => o != null && o.Trim() == "*"))
                errors.Add("CORS AllowCredentials cannot be combined with the '*' origin; list the permitted origins explicitly.");

            foreach (string o in policy.AllowedOrigins)
            {
                if (String.IsNullOrWhiteSpace(o)) errors.Add("CORS AllowedOrigins contains an empty entry.");
                else if (o.Trim() != "*" && !o.Contains("://", StringComparison.Ordinal))
                    errors.Add("CORS origin '" + o + "' must include a scheme, for example https://app.example.com.");
                else if (o.Count(c => c == '*') > 1 || (o.Contains('*') && o.Trim() != "*" && !o.Contains("*.", StringComparison.Ordinal)))
                    errors.Add("CORS origin '" + o + "' may contain at most one leading-label wildcard, for example https://*.example.com.");
            }

            return errors;
        }

        #endregion

        #region Private-Methods

        private static string AllowOriginValue(CorsPolicy policy, string origin)
        {
            bool star = policy.AllowedOrigins.Any(o => o != null && o.Trim() == "*");
            if (star && !policy.AllowCredentials) return "*";
            return origin.Trim();
        }

        private static void AppendVary(NameValueCollection headers, string value)
        {
            string? existing = headers.Get("Vary");
            if (String.IsNullOrEmpty(existing))
            {
                headers.Set("Vary", value);
                return;
            }
            if (existing.Split(',').Any(v => v.Trim().Equals(value, StringComparison.OrdinalIgnoreCase) || v.Trim() == "*")) return;
            headers.Set("Vary", existing + ", " + value);
        }

        #endregion
    }
}
