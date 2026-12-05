#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Validates endpoint, origin, and global policies. Used by the management API (invalid input is rejected
    /// with 400) and at startup (problems are logged). Stateless and thread-safe.
    /// </summary>
    public static class PolicyValidator
    {
        #region Public-Methods

        /// <summary>
        /// Validate endpoint policies.
        /// </summary>
        /// <param name="policies">Policies.</param>
        /// <param name="boundOrigins">Origins bound to the endpoint, used to check pinning targets; null skips that check.</param>
        /// <returns>Error messages; empty when valid.</returns>
        /// <exception cref="ArgumentNullException">Thrown when policies is null.</exception>
        public static List<string> ValidateEndpoint(IEndpointPolicies policies, IEnumerable<string>? boundOrigins = null)
        {
            ArgumentNullException.ThrowIfNull(policies);
            List<string> errors = new List<string>();

            foreach (string host in policies.Hosts)
            {
                if (!HostMatcher.IsValidPattern(host))
                    errors.Add("Host '" + host + "' is not valid; use an exact name, '*', or '*.example.com'.");
            }

            for (int i = 0; i < policies.MatchConditions.Count; i++)
            {
                MatchCondition c = policies.MatchConditions[i];
                string label = "Match condition " + (i + 1) + " (" + c.Source + " '" + c.Name + "')";
                bool needsValue = c.Operator != MatchConditionOperatorEnum.Present && c.Operator != MatchConditionOperatorEnum.Absent;
                if (needsValue && c.Value == null) errors.Add(label + " requires a value for operator " + c.Operator + ".");
                if (c.Operator == MatchConditionOperatorEnum.Regex && !MatchConditionEvaluator.IsValidRegex(c.Value, out string? regexError))
                    errors.Add(label + " has an invalid regular expression: " + regexError);
                if (c.Source == MatchConditionSourceEnum.Header && !IsToken(c.Name))
                    errors.Add(label + " has an invalid header name.");
            }

            for (int i = 0; i < policies.HeaderRules.Count; i++)
            {
                HeaderRule r = policies.HeaderRules[i];
                string label = "Header rule " + (i + 1) + " (" + r.Phase + " " + r.Action + " '" + r.Name + "')";
                if (!IsToken(r.Name)) errors.Add(label + " has an invalid header name.");
                else if (HeaderRuleApplier.IsProtected(r.Name)) errors.Add(label + " targets a protected hop-by-hop or framing header.");
                if (r.Action != HeaderRuleActionEnum.Remove && !HeaderTemplate.Validate(r.Value, out string? unknown))
                    errors.Add(label + " uses unknown template variable '{" + unknown + "}'.");
                if (r.Value != null && (r.Value.Contains('\r') || r.Value.Contains('\n')))
                    errors.Add(label + " value must not contain line breaks.");
            }

            ValidateKeySource(errors, "Rate limit", policies.RateLimit.KeySource, policies.RateLimit.KeyName);

            errors.AddRange(CorsEvaluator.Validate(policies.Cors));

            if (policies.Affinity.KeySource.HasValue)
            {
                if (policies.Affinity.KeySource.Value == RequestKeySourceEnum.Global)
                    errors.Add("Affinity key source 'Global' is not supported; it would pin every client to one origin.");
                else
                    ValidateKeySource(errors, "Affinity", policies.Affinity.KeySource.Value, policies.Affinity.KeyName);
            }
            if (policies.Affinity.Cookie.Enabled && !IsToken(policies.Affinity.Cookie.Name))
                errors.Add("Affinity cookie name '" + policies.Affinity.Cookie.Name + "' is not a valid cookie name.");

            ApiKeyAuthSettings apiKey = policies.Authentication.ApiKey;
            if (apiKey.Enabled)
            {
                if (!IsToken(apiKey.HeaderName)) errors.Add("API key header name '" + apiKey.HeaderName + "' is not valid.");
                for (int i = 0; i < apiKey.Keys.Count; i++)
                {
                    StaticApiKey k = apiKey.Keys[i];
                    bool hasKey = !String.IsNullOrEmpty(k.Key);
                    bool hasHash = !String.IsNullOrEmpty(k.KeySha256);
                    if (!hasKey && !hasHash) errors.Add("API key " + (i + 1) + " ('" + k.Name + "') needs Key or KeySha256.");
                    if (hasHash && !ApiKeyAuthenticator.IsSha256Hex(k.KeySha256)) errors.Add("API key " + (i + 1) + " ('" + k.Name + "') KeySha256 must be 64 hexadecimal characters.");
                    if (hasKey && k.Key!.Length < 16) errors.Add("API key " + (i + 1) + " ('" + k.Name + "') must be at least 16 characters.");
                }
                if (apiKey.Keys.Count == 0 && !apiKey.UseCredentialStore)
                    errors.Add("API key authentication is enabled but no keys are configured and the credential store is disabled.");
            }

            JwtAuthSettings jwt = policies.Authentication.Jwt;
            if (jwt.Enabled)
            {
                bool hasJwks = !String.IsNullOrWhiteSpace(jwt.JwksUrl);
                bool hasSecret = !String.IsNullOrEmpty(jwt.SigningKey);
                if (!hasJwks && !hasSecret) errors.Add("JWT authentication requires JwksUrl or SigningKey.");
                if (hasJwks && (!Uri.TryCreate(jwt.JwksUrl, UriKind.Absolute, out Uri? jwks) || (jwks.Scheme != "https" && jwks.Scheme != "http")))
                    errors.Add("JWT JwksUrl must be an absolute http or https URL.");
                if (hasSecret)
                {
                    byte[]? secret = JwtAuthenticator.DecodeSecret(jwt.SigningKey);
                    if (secret == null) errors.Add("JWT SigningKey is not valid Base64.");
                    else if (secret.Length < 32) errors.Add("JWT SigningKey must be at least 32 bytes (256 bits).");
                }
                foreach (string alg in jwt.AllowedAlgorithms)
                {
                    if (String.Equals(alg, "none", StringComparison.OrdinalIgnoreCase)) errors.Add("JWT algorithm 'none' cannot be allowed.");
                }
                foreach (KeyValuePair<string, string> fc in jwt.ForwardClaims)
                {
                    if (!IsToken(fc.Value)) errors.Add("JWT forwarded claim '" + fc.Key + "' has an invalid header name '" + fc.Value + "'.");
                    else if (HeaderRuleApplier.IsProtected(fc.Value)) errors.Add("JWT forwarded claim '" + fc.Key + "' targets a protected header.");
                }
            }

            foreach (string cidr in policies.IpFilter.Cidrs)
            {
                if (!IpAddressMatcher.TryParseEntry(cidr, out _)) errors.Add("IP filter entry '" + cidr + "' is not a valid address or CIDR range.");
            }

            if (policies.Maintenance.Body != null && !HeaderTemplate.Validate(policies.Maintenance.Body, out string? mUnknown))
                errors.Add("Maintenance body uses unknown template variable '{" + mUnknown + "}'.");

            foreach (int code in policies.RetryPolicy.RetryOnStatusCodes)
            {
                if (code < 100 || code > 599) errors.Add("Retry status code " + code + " is not a valid HTTP status code.");
            }
            if (policies.RetryPolicy.BackoffMaxMs > 0 && policies.RetryPolicy.BackoffMaxMs < policies.RetryPolicy.BackoffBaseMs)
                errors.Add("Retry BackoffMaxMs must be greater than or equal to BackoffBaseMs.");

            HashSet<string>? bound = boundOrigins == null ? null : new HashSet<string>(boundOrigins.Where(o => o != null), StringComparer.Ordinal);
            for (int i = 0; i < policies.PinningRules.Count; i++)
            {
                PinningRule r = policies.PinningRules[i];
                string label = "Pinning rule " + (i + 1) + (String.IsNullOrEmpty(r.Name) ? "" : " ('" + r.Name + "')");
                if (r.KeySource == RequestKeySourceEnum.Global) errors.Add(label + " cannot use key source 'Global'.");
                else ValidateKeySource(errors, label, r.KeySource, r.KeyName);
                if (r.Values.Count == 0) errors.Add(label + " needs at least one value.");
                if (r.Values.Any(v => String.IsNullOrEmpty(v))) errors.Add(label + " contains an empty value.");
                if (bound != null && !bound.Contains(r.Origin)) errors.Add(label + " targets origin '" + r.Origin + "', which is not bound to this endpoint.");
            }

            return errors;
        }

        /// <summary>
        /// Validate origin policies.
        /// </summary>
        /// <param name="policies">Policies.</param>
        /// <returns>Error messages; empty when valid.</returns>
        /// <exception cref="ArgumentNullException">Thrown when policies is null.</exception>
        public static List<string> ValidateOrigin(IOriginPolicies policies)
        {
            ArgumentNullException.ThrowIfNull(policies);
            List<string> errors = new List<string>();

            HealthCheckRules h = policies.HealthCheckRules;
            if (!String.IsNullOrWhiteSpace(h.ExpectedStatusCodes) && !StatusCodeSet.TryParse(h.ExpectedStatusCodes, out _, out string? statusError))
                errors.Add("Health check ExpectedStatusCodes is not valid: " + statusError);
            foreach (string name in h.Headers.Keys)
            {
                if (!IsToken(name)) errors.Add("Health check header '" + name + "' is not a valid header name.");
            }
            if (h.HostHeader != null && (h.HostHeader.Trim().Length == 0 || h.HostHeader.Contains(' ')))
                errors.Add("Health check HostHeader is not valid.");

            return errors;
        }

        /// <summary>
        /// Validate global settings that contain policies (forwarding, default CORS, and error templates).
        /// </summary>
        /// <param name="forwarding">Forwarding settings; may be null.</param>
        /// <param name="cors">Default CORS policy; may be null.</param>
        /// <param name="errorResponses">Error templates; may be null.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateGlobal(ForwardingSettings? forwarding, CorsPolicy? cors, IEnumerable<ErrorResponseTemplate>? errorResponses)
        {
            List<string> errors = new List<string>();

            if (forwarding != null)
            {
                foreach (string cidr in forwarding.TrustedProxies)
                {
                    if (!IpAddressMatcher.TryParseEntry(cidr, out _)) errors.Add("Trusted proxy '" + cidr + "' is not a valid address or CIDR range.");
                }
            }

            errors.AddRange(CorsEvaluator.Validate(cors));

            if (errorResponses != null)
            {
                HashSet<int> seen = new HashSet<int>();
                foreach (ErrorResponseTemplate t in errorResponses)
                {
                    if (t == null) continue;
                    if (!seen.Add(t.StatusCode)) errors.Add("Error response template for status " + t.StatusCode + " is defined more than once.");
                    if (!HeaderTemplate.Validate(t.Body, out string? unknown, ErrorResponseRenderer.TemplateVariables))
                        errors.Add("Error response template for status " + t.StatusCode + " uses unknown variable '{" + unknown + "}'.");
                }
            }

            return errors;
        }

        /// <summary>
        /// Determine whether a value is a valid HTTP token (header or cookie name).
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <returns>True if valid.</returns>
        public static bool IsToken(string? value)
        {
            if (String.IsNullOrEmpty(value)) return false;
            foreach (char c in value)
            {
                if (c <= 32 || c >= 127) return false;
                if ("()<>@,;:\\\"/[]?={}".IndexOf(c) >= 0) return false;
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private static void ValidateKeySource(List<string> errors, string label, RequestKeySourceEnum source, string? name)
        {
            switch (source)
            {
                case RequestKeySourceEnum.Header:
                case RequestKeySourceEnum.Cookie:
                case RequestKeySourceEnum.Query:
                case RequestKeySourceEnum.RouteParameter:
                    if (String.IsNullOrWhiteSpace(name)) errors.Add(label + " key source " + source + " requires KeyName.");
                    else if ((source == RequestKeySourceEnum.Header || source == RequestKeySourceEnum.Cookie) && !IsToken(name.Trim()))
                        errors.Add(label + " KeyName '" + name + "' is not a valid " + source.ToString().ToLowerInvariant() + " name.");
                    break;
            }
        }

        #endregion
    }
}
