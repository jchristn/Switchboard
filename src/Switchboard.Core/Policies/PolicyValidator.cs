#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Validates endpoint, origin, and global policies. Used by the management API (invalid input is rejected
    /// with 400) and at startup (problems are logged). Stateless and thread-safe.
    /// </summary>
    public static class PolicyValidator
    {
        #region Public-Members

        /// <summary>
        /// Error code for an <c>Affinity.LearnedRefreshIntervalSeconds</c> that is positive but not less than half of
        /// <c>Affinity.LearnedTtlSeconds</c> (7.2.0).
        /// </summary>
        public const string InvalidLearnedRefreshIntervalCode = "InvalidLearnedRefreshInterval";

        /// <summary>
        /// Maximum entries in an endpoint's <c>Hosts</c>.
        /// </summary>
        public const int MaxHosts = 64;

        /// <summary>
        /// Maximum entries in an endpoint's <c>MatchConditions</c>.
        /// </summary>
        public const int MaxMatchConditions = 64;

        /// <summary>
        /// Maximum nesting depth of an endpoint's <c>Match</c> expression (7.4.0); the root is level 1.
        /// </summary>
        public const int MaxMatchExpressionDepth = 8;

        /// <summary>
        /// Maximum nodes (groups and conditions) in an endpoint's <c>Match</c> expression (7.4.0).
        /// </summary>
        public const int MaxMatchExpressionNodes = 128;

        /// <summary>
        /// Code of the <c>/config/validate</c> issue for a problem in an endpoint's <c>Match</c> expression (7.4.0). Every
        /// such message starts with <see cref="MatchExpressionField"/> followed by <c>.</c> or <c>:</c>.
        /// </summary>
        public const string InvalidMatchExpressionCode = "InvalidMatchExpression";

        /// <summary>
        /// Field name that starts every message about an endpoint's <c>Match</c> expression (7.4.0).
        /// </summary>
        public const string MatchExpressionField = "Match";

        /// <summary>
        /// Maximum entries in an endpoint's <c>HeaderRules</c>.
        /// </summary>
        public const int MaxHeaderRules = 128;

        /// <summary>
        /// Maximum entries in an endpoint's <c>PinningRules</c>.
        /// </summary>
        public const int MaxPinningRules = 64;

        /// <summary>
        /// Maximum entries in one pinning rule's <c>Values</c>.
        /// </summary>
        public const int MaxPinningValues = 256;

        /// <summary>
        /// Maximum entries in <c>Authentication.ApiKey.Keys</c>.
        /// </summary>
        public const int MaxApiKeys = 256;

        /// <summary>
        /// Maximum entries in each JWT list (<c>ValidIssuers</c>, <c>ValidAudiences</c>, <c>AllowedAlgorithms</c>,
        /// <c>ForwardClaims</c>).
        /// </summary>
        public const int MaxJwtListEntries = 64;

        /// <summary>
        /// Maximum entries in <c>Authentication.Basic.Users</c> (7.4.0).
        /// </summary>
        public const int MaxBasicUsers = 256;

        /// <summary>
        /// Maximum entries in each forward authentication header list (<c>RequestHeaders</c>, <c>ResponseHeaders</c>; 7.4.0).
        /// </summary>
        public const int MaxForwardAuthHeaders = 64;

        /// <summary>
        /// Longest <c>Authentication.Basic.Realm</c>: 128 characters (7.4.0).
        /// </summary>
        public const int MaxBasicRealmLength = 128;

        /// <summary>
        /// Maximum entries in <c>RetryPolicy.RetryOnStatusCodes</c>.
        /// </summary>
        public const int MaxRetryStatusCodes = 64;

        /// <summary>
        /// Maximum entries in <c>IpFilter.Cidrs</c> and in <c>Forwarding.TrustedProxies</c>.
        /// </summary>
        public const int MaxCidrs = 256;

        /// <summary>
        /// Maximum entries in each CORS list (<c>AllowedOrigins</c>, <c>AllowedMethods</c>, <c>AllowedHeaders</c>,
        /// <c>ExposedHeaders</c>), endpoint or global.
        /// </summary>
        public const int MaxCorsListEntries = 128;

        /// <summary>
        /// Maximum entries in an origin's <c>HealthCheckRules.Headers</c>.
        /// </summary>
        public const int MaxHealthCheckHeaders = 64;

        /// <summary>
        /// Maximum entries in a credential's <c>ApiKeyEndpoints</c>.
        /// </summary>
        public const int MaxApiKeyEndpoints = 256;

        /// <summary>
        /// Maximum entries in <c>Compression.ContentTypes</c>.
        /// </summary>
        public const int MaxCompressionContentTypes = 64;

        /// <summary>
        /// Maximum entries in <c>Cache.VaryHeaders</c>.
        /// </summary>
        public const int MaxCacheVaryHeaders = 16;

        /// <summary>
        /// Maximum entries in an endpoint's <c>Listeners</c>.
        /// </summary>
        public const int MaxListeners = 64;

        /// <summary>
        /// Maximum entries in <c>ErrorResponses</c>: one template per status code from 400 to 599.
        /// </summary>
        public const int MaxErrorResponses = 200;

        /// <summary>
        /// Maximum route patterns in <c>Hooks.DecisionBodyRoutes</c>, counted over every method.
        /// </summary>
        public const int MaxDecisionBodyRoutes = 64;

        /// <summary>
        /// Code of the <c>/config/validate</c> issue for a problem in an endpoint's <c>Hooks.ResponseModeRules</c> (added in
        /// 7.2.0). Every such message starts with <see cref="ResponseModeRulesField"/>.
        /// </summary>
        public const string InvalidResponseModeRuleCode = "InvalidResponseModeRule";

        /// <summary>
        /// Field name that starts every message about an endpoint's <c>Hooks.ResponseModeRules</c>.
        /// </summary>
        public const string ResponseModeRulesField = "Hooks.ResponseModeRules";

        /// <summary>
        /// <c>/config/validate</c> code for a problem with an endpoint's <c>Action</c>, <c>Respond</c>, or <c>Redirect</c>
        /// (7.4.0); every such message starts with one of those field names.
        /// </summary>
        public const string InvalidEndpointActionCode = "InvalidEndpointAction";

        /// <summary>
        /// <c>/config/validate</c> code for a problem with an endpoint's <c>ResponseRules</c> (7.4.0); every such message
        /// starts with <see cref="ResponseRulesField"/>.
        /// </summary>
        public const string InvalidResponseRuleCode = "InvalidResponseRule";

        /// <summary>
        /// The field name that starts every <c>ResponseRules</c> problem message.
        /// </summary>
        public const string ResponseRulesField = "ResponseRules";

        /// <summary>
        /// Maximum number of response rules per endpoint (7.4.0).
        /// </summary>
        public const int MaxResponseRules = 32;

        /// <summary>
        /// Maximum number of headers in a <see cref="StaticResponse"/> (7.4.0).
        /// </summary>
        public const int MaxStaticHeaders = 32;

        /// <summary>
        /// Maximum length, in characters, of a <see cref="StaticResponse.Body"/> template (7.4.0): 256 KiB.
        /// </summary>
        public const int MaxStaticBodyLength = 262144;

        /// <summary>
        /// Maximum length of a <see cref="ResponseRule.Name"/> (7.4.0).
        /// </summary>
        public const int MaxResponseRuleNameLength = 64;

        #endregion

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

            // Embedded lists have fixed maximum sizes, so a single endpoint record stays bounded.
            CheckCount(errors, "Hosts", policies.Hosts.Count, MaxHosts);
            CheckCount(errors, "MatchConditions", policies.MatchConditions.Count, MaxMatchConditions);
            CheckCount(errors, "HeaderRules", policies.HeaderRules.Count, MaxHeaderRules);
            CheckCount(errors, "PinningRules", policies.PinningRules.Count, MaxPinningRules);
            for (int i = 0; i < policies.PinningRules.Count; i++)
                CheckCount(errors, "PinningRules[" + i + "].Values", policies.PinningRules[i].Values.Count, MaxPinningValues);
            CheckCount(errors, "Authentication.ApiKey.Keys", policies.Authentication.ApiKey.Keys.Count, MaxApiKeys);
            CheckCount(errors, "Authentication.Jwt.ValidIssuers", policies.Authentication.Jwt.ValidIssuers.Count, MaxJwtListEntries);
            CheckCount(errors, "Authentication.Jwt.ValidAudiences", policies.Authentication.Jwt.ValidAudiences.Count, MaxJwtListEntries);
            CheckCount(errors, "Authentication.Jwt.AllowedAlgorithms", policies.Authentication.Jwt.AllowedAlgorithms.Count, MaxJwtListEntries);
            CheckCount(errors, "Authentication.Jwt.ForwardClaims", policies.Authentication.Jwt.ForwardClaims.Count, MaxJwtListEntries);
            CheckCount(errors, "Authentication.Basic.Users", policies.Authentication.Basic.Users.Count, MaxBasicUsers);
            CheckCount(errors, "Authentication.ForwardAuth.RequestHeaders", policies.Authentication.ForwardAuth.RequestHeaders.Count, MaxForwardAuthHeaders);
            CheckCount(errors, "Authentication.ForwardAuth.ResponseHeaders", policies.Authentication.ForwardAuth.ResponseHeaders.Count, MaxForwardAuthHeaders);
            CheckCount(errors, "RetryPolicy.RetryOnStatusCodes", policies.RetryPolicy.RetryOnStatusCodes.Count, MaxRetryStatusCodes);
            CheckCount(errors, "IpFilter.Cidrs", policies.IpFilter.Cidrs.Count, MaxCidrs);
            CheckCount(errors, "Compression.ContentTypes", policies.Compression.ContentTypes.Count, MaxCompressionContentTypes);
            CheckCount(errors, "Cache.VaryHeaders", policies.Cache.VaryHeaders.Count, MaxCacheVaryHeaders);
            CheckCorsCounts(errors, "Cors", policies.Cors);

            foreach (string host in policies.Hosts)
            {
                if (!HostMatcher.IsValidPattern(host))
                    errors.Add("Host '" + host + "' is not valid; use an exact name, '*', or '*.example.com'.");
            }

            for (int i = 0; i < policies.MatchConditions.Count; i++)
            {
                MatchCondition c = policies.MatchConditions[i];
                string label = "Match condition " + (i + 1) + " (" + c.Source + (MatchConditionEvaluator.UsesName(c.Source) ? " '" + c.Name + "'" : "") + ")";
                ValidateCondition(errors, label, c, false);
            }

            errors.AddRange(ValidateMatchExpression(policies.Match));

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
            if (policies.Affinity.LearnFromResponseHeader != null && !IsToken(policies.Affinity.LearnFromResponseHeader))
                errors.Add("Affinity LearnFromResponseHeader '" + policies.Affinity.LearnFromResponseHeader + "' is not a valid header name.");

            LoadBalancingKeyPolicy lbKey = policies.LoadBalancingKey;
            if (lbKey.KeySource == RequestKeySourceEnum.Global)
                errors.Add("LoadBalancingKey key source 'Global' is not supported; it would send every request to one origin.");
            else
                ValidateKeySource(errors, "LoadBalancingKey", lbKey.KeySource, lbKey.KeyName);
            if (lbKey.Fallback == LoadBalancingMode.Hash)
                errors.Add("LoadBalancingKey Fallback cannot be Hash; it is the mode used when the request has no key.");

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

            ValidateBasic(errors, policies.Authentication.Basic);
            ValidateForwardAuth(errors, policies.Authentication.ForwardAuth);

            foreach (string cidr in policies.IpFilter.Cidrs)
            {
                if (!IpAddressMatcher.TryParseEntry(cidr, out _)) errors.Add("IP filter entry '" + cidr + "' is not a valid address or CIDR range.");
            }

            if (policies.Maintenance.Body != null && !HeaderTemplate.Validate(policies.Maintenance.Body, out string? mUnknown))
                errors.Add("Maintenance body uses unknown template variable '{" + mUnknown + "}'.");

            if (policies.Compression.Enabled && policies.Compression.ContentTypes.Count == 0)
                errors.Add("Compression is enabled but ContentTypes is empty, so nothing would be compressed.");
            foreach (string ct in policies.Compression.ContentTypes)
            {
                if (!IsContentTypePattern(ct))
                    errors.Add("Compression content type '" + ct + "' must be type/subtype, type/*, or type/*+suffix.");
            }

            foreach (string name in policies.Cache.VaryHeaders)
            {
                if (!IsToken(name)) errors.Add("Cache vary header '" + name + "' is not a valid header name.");
            }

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

            ValidateHooks(errors, policies.Hooks);
            ValidateEndpointAction(errors, policies, bound);
            ValidateResponseRules(errors, policies.ResponseRules);

            if (policies.History?.Redaction != null)
                errors.AddRange(HistoryRedactor.Validate(policies.History.Redaction.Rules, "History.Redaction.Rules"));

            return errors;
        }

        /// <summary>
        /// Policies a non-proxy endpoint (<c>Action</c> <c>Respond</c> or <c>Redirect</c>, 7.4.0) has set but never uses,
        /// because they only concern origins: retries and waiting for an origin, timeouts, affinity, caching, pinning,
        /// the load-balancing key, response rules, and response transform rules. Reported as <c>/config/validate</c>
        /// warnings (<c>StaticEndpointIgnoredPolicy</c>), not errors, so switching an endpoint between actions keeps its
        /// settings.
        /// </summary>
        /// <param name="policies">Policies.</param>
        /// <returns>Field names; empty for a proxy endpoint or when none is set.</returns>
        /// <exception cref="ArgumentNullException">Thrown when policies is null.</exception>
        public static List<string> FindIgnoredForAction(IEndpointPolicies policies)
        {
            ArgumentNullException.ThrowIfNull(policies);
            List<string> fields = new List<string>();
            if (policies.Action == EndpointActionEnum.Proxy) return fields;
            if (policies.RetryPolicy.WaitForOriginMs > 0) fields.Add("RetryPolicy.WaitForOriginMs");
            if (policies.RetryPolicy.RetryOnStatusCodes.Count > 0) fields.Add("RetryPolicy.RetryOnStatusCodes");
            if (policies.Timeouts.ConnectTimeoutMs > 0 || policies.Timeouts.ResponseHeadersTimeoutMs > 0 || policies.Timeouts.IdleTimeoutMs > 0) fields.Add("Timeouts");
            if (policies.Affinity.KeySource.HasValue || policies.Affinity.Cookie.Enabled || policies.Affinity.LearnFromResponseHeader != null) fields.Add("Affinity");
            if (policies.Cache.Enabled) fields.Add("Cache");
            if (policies.PinningRules.Count > 0) fields.Add("PinningRules");
            if (policies.ResponseRules.Count > 0) fields.Add("ResponseRules");
            if (policies.Hooks.ResponseModeRules.Count > 0) fields.Add("Hooks.ResponseModeRules");
            return fields;
        }

        /// <summary>
        /// Validate <see cref="AffinityPolicy.LearnedRefreshIntervalSeconds"/> against
        /// <see cref="AffinityPolicy.LearnedTtlSeconds"/> (7.2.0): a positive interval must be less than half of the
        /// time-to-live, or an entry could expire between two refreshes while it is in use. Reported with the code
        /// <see cref="InvalidLearnedRefreshIntervalCode"/>, not as part of <see cref="ValidateEndpoint"/>.
        /// </summary>
        /// <param name="affinity">Affinity policy; null returns no errors.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateLearnedRefreshInterval(AffinityPolicy? affinity)
        {
            List<string> errors = new List<string>();
            if (affinity == null || IsLearnedRefreshIntervalUsable(affinity)) return errors;
            errors.Add("Affinity.LearnedRefreshIntervalSeconds (" + affinity.LearnedRefreshIntervalSeconds
                + ") must be less than half of Affinity.LearnedTtlSeconds (" + affinity.LearnedTtlSeconds
                + "), or an entry could expire between two refreshes while it is in use. Use 0 to refresh on every request.");
            return errors;
        }

        /// <summary>
        /// Whether <see cref="AffinityPolicy.LearnedRefreshIntervalSeconds"/> is 0 or less than half of
        /// <see cref="AffinityPolicy.LearnedTtlSeconds"/>.
        /// </summary>
        /// <param name="affinity">Affinity policy; null returns true.</param>
        /// <returns>True when the interval can be used as configured.</returns>
        public static bool IsLearnedRefreshIntervalUsable(AffinityPolicy? affinity)
        {
            if (affinity == null) return true;
            int interval = affinity.LearnedRefreshIntervalSeconds;
            return interval == 0 || (long)interval * 2 < affinity.LearnedTtlSeconds;
        }

        /// <summary>
        /// Validate an endpoint's <c>Hooks</c> policy: key syntax, the decision body routes (method names, route
        /// pattern syntax, and the count limit), and the response mode rules (count, content type, mode). Numeric fields are clamped by their setters and never fail here. Whether
        /// the running process has a handler for a key is not checked here (that is the <c>HookHandlerNotRegistered</c>
        /// warning of <c>/config/validate</c>).
        /// </summary>
        /// <param name="hooks">Hooks policy; null returns no errors.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateHooks(EndpointHooksPolicy? hooks)
        {
            List<string> errors = new List<string>();
            ValidateHooks(errors, hooks);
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
            return ValidateOrigin(policies, null);
        }

        /// <summary>
        /// Validate an origin's policies, including checks that depend on whether the origin uses TLS.
        /// </summary>
        /// <param name="policies">Origin policies.</param>
        /// <param name="secure">True for an https origin, false for http, null when unknown (scheme checks skipped).</param>
        /// <returns>Error messages; empty when valid.</returns>
        /// <exception cref="ArgumentNullException">Thrown when policies is null.</exception>
        public static List<string> ValidateOrigin(IOriginPolicies policies, bool? secure)
        {
            return ValidateOrigin(policies, secure, OriginTypeEnum.Http);
        }

        /// <summary>
        /// Validate an origin's policies for its type. A <see cref="OriginTypeEnum.Tcp"/> origin ignores <c>Ssl</c>,
        /// <c>Connection.Protocol</c>, and <c>Connection.Tls</c> (the TCP proxy relays bytes and never makes TLS to the
        /// origin), so the scheme and TLS checks are skipped for it.
        /// </summary>
        /// <param name="policies">Origin policies.</param>
        /// <param name="secure">True for an https origin, false for http, null when unknown (scheme checks skipped).</param>
        /// <param name="type">Origin type.</param>
        /// <returns>Error messages; empty when valid.</returns>
        /// <exception cref="ArgumentNullException">Thrown when policies is null.</exception>
        public static List<string> ValidateOrigin(IOriginPolicies policies, bool? secure, OriginTypeEnum type)
        {
            ArgumentNullException.ThrowIfNull(policies);
            if (type == OriginTypeEnum.Tcp) secure = null;
            bool checkTls = type != OriginTypeEnum.Tcp;
            List<string> errors = new List<string>();

            HealthCheckRules h = policies.HealthCheckRules;
            CheckCount(errors, "HealthCheckRules.Headers", h.Headers.Count, MaxHealthCheckHeaders);
            if (!String.IsNullOrWhiteSpace(h.ExpectedStatusCodes) && !StatusCodeSet.TryParse(h.ExpectedStatusCodes, out _, out string? statusError))
                errors.Add("Health check ExpectedStatusCodes is not valid: " + statusError);
            foreach (string name in h.Headers.Keys)
            {
                if (!IsToken(name)) errors.Add("Health check header '" + name + "' is not a valid header name.");
            }
            if (h.HostHeader != null && (h.HostHeader.Trim().Length == 0 || h.HostHeader.Contains(' ')))
                errors.Add("Health check HostHeader is not valid.");

            if (secure == false && policies.Connection.Protocol == OriginProtocolEnum.Http3)
                errors.Add("Connection Protocol Http3 requires an https origin (Ssl true); HTTP/3 runs over QUIC with TLS.");
            if (checkTls && policies.Connection.ExpandAddresses && policies.Connection.Protocol == OriginProtocolEnum.Http3)
                errors.Add("Connection ExpandAddresses cannot be used with Protocol Http3: QUIC connections resolve the hostname themselves, so they cannot be pinned to one instance's address.");

            OriginSrvSettings? srv = policies.Connection.Srv;
            if (srv != null)
            {
                if (srv.Name == null)
                    errors.Add("Connection Srv requires Name, the SRV owner name to look up (for example _http._tcp.api.example.com).");
                else if (!IsDnsName(srv.Name))
                    errors.Add("Connection Srv Name '" + srv.Name + "' is not a valid DNS name.");
                if (policies.Connection.ExpandAddresses)
                    errors.Add("Connection Srv and ExpandAddresses cannot both be set: SRV discovery already expands the origin, from its SRV records.");
                if (checkTls && policies.Connection.Protocol == OriginProtocolEnum.Http3)
                    errors.Add("Connection Srv cannot be used with Protocol Http3: QUIC connections resolve the hostname themselves, so they cannot be pinned to one instance's address.");
                if (srv.MaxRefreshSeconds < srv.MinRefreshSeconds)
                    errors.Add("Connection Srv MaxRefreshSeconds (" + srv.MaxRefreshSeconds + ") must not be less than MinRefreshSeconds (" + srv.MinRefreshSeconds + ").");
                CheckCount(errors, "Connection.Srv.Resolvers", srv.Resolvers.Count, OriginSrvSettings.MaxResolvers);
                foreach (string resolver in srv.Resolvers)
                {
                    if (!Switchboard.Core.Dns.DnsServerDiscovery.TryParseServer(resolver, out _))
                        errors.Add("Connection Srv resolver '" + resolver + "' is not an IP address or address:port.");
                }
            }

            if (!checkTls) return errors;

            OriginTlsSettings tls = policies.Connection.Tls;
            if (tls.ServerName != null && (tls.ServerName.Contains(' ') || tls.ServerName.Contains('/') || tls.ServerName.Contains(':')))
                errors.Add("Connection Tls ServerName must be a host name.");
            if (tls.ClientKeyFile != null && tls.ClientCertificateFile == null)
                errors.Add("Connection Tls ClientKeyFile requires ClientCertificateFile.");
            if (secure != false)
            {
                string? fileProblem = OriginTls.Check(tls);
                if (fileProblem != null) errors.Add(fileProblem);
            }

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
                CheckCount(errors, "Forwarding.TrustedProxies", forwarding.TrustedProxies.Count, MaxCidrs);
                foreach (string cidr in forwarding.TrustedProxies)
                {
                    if (!IpAddressMatcher.TryParseEntry(cidr, out _)) errors.Add("Trusted proxy '" + cidr + "' is not a valid address or CIDR range.");
                }
            }

            CheckCorsCounts(errors, "Cors", cors);
            errors.AddRange(CorsEvaluator.Validate(cors));

            if (errorResponses != null)
            {
                CheckCount(errors, "ErrorResponses", errorResponses.Count(), MaxErrorResponses);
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
        /// Validate a match expression (7.4.0): every node has exactly one member (<c>All</c>, <c>Any</c>, <c>Not</c>, or
        /// <c>Condition</c>), groups are not empty, nesting is at most <see cref="MaxMatchExpressionDepth"/> levels and the
        /// whole expression at most <see cref="MaxMatchExpressionNodes"/> nodes, and every condition is valid as in
        /// <c>MatchConditions</c>, except that a regular expression must be supported by the non-backtracking engine.
        /// Every message starts with <see cref="MatchExpressionField"/> and the node's path, for example
        /// <c>Match.Any[1].Not.Condition (Header 'x-beta'): requires a value for operator Equals.</c>
        /// </summary>
        /// <param name="expression">Expression; null is valid.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateMatchExpression(MatchExpression? expression)
        {
            List<string> errors = new List<string>();
            if (expression == null) return errors;

            MatchExpressionEvaluator.Measure(expression, out int nodes, out int depth);
            if (depth > MaxMatchExpressionDepth)
            {
                errors.Add(MatchExpressionField + ": nested more than " + MaxMatchExpressionDepth + " levels deep.");
                return errors;
            }
            if (nodes > MaxMatchExpressionNodes)
            {
                errors.Add(MatchExpressionField + ": has " + nodes + " nodes; at most " + MaxMatchExpressionNodes + " are allowed.");
                return errors;
            }

            ValidateMatchNode(errors, MatchExpressionField, expression);
            return errors;
        }

        /// <summary>
        /// Validate the automatic TLS settings: <c>Acme.HostNames</c> holds at most <see cref="AcmeSettings.MaxHostNames"/>
        /// (100) entries, the most names one certificate order takes.
        /// </summary>
        /// <param name="acme">ACME settings; may be null.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateAcme(AcmeSettings? acme)
        {
            List<string> errors = new List<string>();
            if (acme != null) CheckCount(errors, "Acme.HostNames", acme.HostNames.Count, AcmeSettings.MaxHostNames);
            return errors;
        }

        /// <summary>
        /// Validate the DNS-01 settings (7.4.0). With <c>Acme.ChallengeType</c> <c>Dns01</c> on an enabled ACME, a provider
        /// is required (unless the host supplies one) with the settings it needs. Whatever the challenge type, the formats
        /// that are set are checked: resolvers, the webhook URL, the RFC 2136 server, TSIG key, and algorithm.
        /// </summary>
        /// <param name="acme">ACME settings; may be null.</param>
        /// <param name="hostProvider">True when the host supplies a DNS provider in code.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateAcmeDns(AcmeSettings? acme, bool hostProvider = false)
        {
            List<string> errors = new List<string>();
            if (acme == null) return errors;
            AcmeDnsSettings dns = acme.Dns;
            CheckCount(errors, "Acme.Dns.Resolvers", dns.Resolvers.Count, AcmeDnsSettings.MaxResolvers);
            foreach (string resolver in dns.Resolvers)
            {
                if (!Switchboard.Core.Acme.Dns.DnsServerAddress.TryParse(resolver, out _))
                    errors.Add("Acme.Dns.Resolvers: '" + resolver + "' is not host or host:port.");
            }
            if (dns.Webhook.Url != null && !Switchboard.Core.Acme.Dns.WebhookDnsProvider.IsValidUrl(dns.Webhook.Url))
                errors.Add("Acme.Dns.Webhook.Url must be an absolute http or https URL.");
            if (dns.Rfc2136.Server != null && !Switchboard.Core.Acme.Dns.DnsServerAddress.TryParse(dns.Rfc2136.Server, out _))
                errors.Add("Acme.Dns.Rfc2136.Server must be host or host:port.");
            if (!Switchboard.Core.Acme.Dns.DnsTsig.IsSupported(dns.Rfc2136.TsigAlgorithm))
                errors.Add("Acme.Dns.Rfc2136.TsigAlgorithm must be hmac-sha256 or hmac-sha512.");
            if (!String.IsNullOrEmpty(dns.Rfc2136.TsigSecret) && !IsBase64(dns.Rfc2136.TsigSecret))
                errors.Add("Acme.Dns.Rfc2136.TsigSecret must be base64.");
            if ((dns.Rfc2136.TsigKeyName != null) != !String.IsNullOrEmpty(dns.Rfc2136.TsigSecret))
                errors.Add("Acme.Dns.Rfc2136.TsigKeyName and TsigSecret go together: set both or neither.");

            if (!acme.Enable || acme.ChallengeType != AcmeChallengeTypeEnum.Dns01 || hostProvider) return errors;
            switch (dns.Provider)
            {
                case AcmeDnsProviderEnum.None:
                    errors.Add("Acme.ChallengeType is Dns01, so Acme.Dns.Provider is required (Cloudflare, Route53, Rfc2136, or Webhook).");
                    break;
                case AcmeDnsProviderEnum.Cloudflare:
                    if (String.IsNullOrWhiteSpace(dns.Cloudflare.ApiToken)) errors.Add("Acme.Dns.Cloudflare.ApiToken is required for the Cloudflare DNS provider.");
                    break;
                case AcmeDnsProviderEnum.Route53:
                    bool settingsKey = dns.Route53.AccessKeyId != null;
                    bool environmentKey = !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID")) && !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY"));
                    if (settingsKey && String.IsNullOrEmpty(dns.Route53.SecretAccessKey)) errors.Add("Acme.Dns.Route53.SecretAccessKey is required with AccessKeyId.");
                    if (!settingsKey && !environmentKey) errors.Add("Acme.Dns.Route53 needs AccessKeyId and SecretAccessKey (or the AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY environment variables).");
                    break;
                case AcmeDnsProviderEnum.Rfc2136:
                    if (dns.Rfc2136.Server == null) errors.Add("Acme.Dns.Rfc2136.Server is required for the RFC 2136 DNS provider.");
                    break;
                case AcmeDnsProviderEnum.Webhook:
                    if (dns.Webhook.Url == null) errors.Add("Acme.Dns.Webhook.Url is required for the webhook DNS provider.");
                    break;
            }
            return errors;
        }

        /// <summary>
        /// Validate the embedded lists of a credential: <c>ApiKeyEndpoints</c> holds at most
        /// <see cref="MaxApiKeyEndpoints"/> entries.
        /// </summary>
        /// <param name="apiKeyEndpoints">The credential's ApiKeyEndpoints; null is treated as empty.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateCredential(IReadOnlyCollection<string>? apiKeyEndpoints)
        {
            List<string> errors = new List<string>();
            CheckCount(errors, "ApiKeyEndpoints", apiKeyEndpoints?.Count ?? 0, MaxApiKeyEndpoints);
            return errors;
        }

        /// <summary>
        /// Validate an endpoint's <c>Listeners</c> list: at most <see cref="MaxListeners"/> entries, each a valid listener
        /// identifier (1 to 64 letters, digits, <c>-</c>, or <c>_</c>), without duplicates. A listener that does not exist
        /// on this instance is not an error (the endpoint is then inactive here; <c>/config/validate</c> warns).
        /// </summary>
        /// <param name="listeners">The endpoint's Listeners; null is treated as empty.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateEndpointListeners(IReadOnlyCollection<string>? listeners)
        {
            List<string> errors = new List<string>();
            if (listeners == null) return errors;
            CheckCount(errors, "Listeners", listeners.Count, MaxListeners);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? id in listeners)
            {
                if (!Switchboard.Core.Settings.ListenerValidator.IsValidId(id))
                    errors.Add("Listeners: '" + (id ?? "null") + "' is not a valid listener identifier (use 1 to 64 letters, digits, '-', or '_')");
                else if (!seen.Add(id!))
                    errors.Add("Listeners: '" + id + "' is listed more than once");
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

        /// <summary>
        /// Whether a value is a compressible content type pattern: <c>type/subtype</c>, <c>type/*</c>,
        /// <c>type/*+suffix</c>, or <c>*/*</c>.
        /// </summary>
        /// <param name="value">Value; may be null.</param>
        /// <returns>True when valid.</returns>
        public static bool IsContentTypePattern(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            int slash = v.IndexOf('/');
            if (slash <= 0 || slash == v.Length - 1 || v.IndexOf('/', slash + 1) >= 0) return false;
            string type = v.Substring(0, slash);
            string sub = v.Substring(slash + 1);
            if (type == "*") return sub == "*";
            if (!IsToken(type) || type.Contains('*')) return false;
            if (sub == "*") return true;
            if (sub.StartsWith("*+", StringComparison.Ordinal)) return sub.Length > 2 && IsToken(sub.Substring(2)) && !sub.Substring(2).Contains('*');
            return IsToken(sub) && !sub.Contains('*');
        }

        #endregion

        #region Private-Methods-Authentication

        private static void ValidateBasic(List<string> errors, BasicAuthSettings basic)
        {
            if (!basic.Enabled) return;

            string realm = basic.Realm;
            if (realm.Length > MaxBasicRealmLength) errors.Add("Basic authentication Realm must be at most " + MaxBasicRealmLength + " characters.");
            if (realm.Any(c => c == '"' || c == '\\' || Char.IsControl(c))) errors.Add("Basic authentication Realm must not contain double quotes, backslashes, or control characters.");
            if (basic.Users.Count == 0) errors.Add("Basic authentication is enabled but no users are configured.");

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < basic.Users.Count; i++)
            {
                BasicAuthUser? u = basic.Users[i];
                if (u == null) { errors.Add("Basic user " + (i + 1) + " is empty."); continue; }
                string label = "Basic user " + (i + 1) + " ('" + u.Username + "')";
                if (u.Username.Length == 0) errors.Add("Basic user " + (i + 1) + " needs a Username.");
                else if (u.Username.Length > 256) errors.Add(label + " Username must be at most 256 characters.");
                else if (u.Username.Contains(':') || u.Username.Any(Char.IsControl)) errors.Add(label + " Username must not contain a colon or control characters.");
                else if (!seen.Add(u.Username)) errors.Add(label + " is a duplicate; user names must be unique.");
                if (u.PasswordHash.Length == 0) errors.Add(label + " needs a PasswordHash; make one with POST /auth/basic/hash.");
                else if (!Switchboard.Core.Security.PasswordHasher.IsWellFormed(u.PasswordHash))
                    errors.Add(label + " PasswordHash is not a pbkdf2-sha256$<iterations>$<salt>$<hash> string; make one with POST /auth/basic/hash.");
            }
        }

        private static void ValidateForwardAuth(List<string> errors, ForwardAuthSettings fa)
        {
            if (!fa.Enabled) return;

            if (fa.Url == null) errors.Add("Forward authentication requires Url.");
            else if (!ForwardAuthenticator.TryParseUrl(fa.Url, out _)) errors.Add("Forward authentication Url must be an absolute http or https URL without user information.");

            if (fa.Method != "GET" && fa.Method != "HEAD" && fa.Method != "POST")
                errors.Add("Forward authentication Method must be GET, HEAD, or POST.");

            foreach (string name in fa.RequestHeaders)
            {
                if (!IsToken(name?.Trim())) errors.Add("Forward authentication request header '" + name + "' is not a valid header name.");
            }

            foreach (string name in fa.ResponseHeaders)
            {
                string? n = name?.Trim();
                if (!IsToken(n)) errors.Add("Forward authentication response header '" + name + "' is not a valid header name.");
                else if (!ForwardAuthenticator.IsCopyable(n)) errors.Add("Forward authentication response header '" + name + "' targets a protected header (hop-by-hop, framing, or Host).");
            }

            if (fa.IdentityHeader != null && !IsToken(fa.IdentityHeader))
                errors.Add("Forward authentication IdentityHeader '" + fa.IdentityHeader + "' is not a valid header name.");
            if (fa.CacheKeyHeader != null && !IsToken(fa.CacheKeyHeader))
                errors.Add("Forward authentication CacheKeyHeader '" + fa.CacheKeyHeader + "' is not a valid header name.");
            if (fa.CacheKeyCookie != null && !IsToken(fa.CacheKeyCookie))
                errors.Add("Forward authentication CacheKeyCookie '" + fa.CacheKeyCookie + "' is not a valid cookie name.");
            if (fa.CacheTtlSeconds > 0 && fa.CacheKeyHeader == null && fa.CacheKeyCookie == null)
                errors.Add("Forward authentication CacheTtlSeconds requires CacheKeyHeader or CacheKeyCookie, the credential that keys the cache.");

            OriginTlsSettings tls = fa.Tls;
            if (tls.ServerName != null && (tls.ServerName.Contains(' ') || tls.ServerName.Contains('/') || tls.ServerName.Contains(':')))
                errors.Add("Forward authentication Tls ServerName must be a host name.");
            if (tls.ClientKeyFile != null && tls.ClientCertificateFile == null)
                errors.Add("Forward authentication Tls ClientKeyFile requires ClientCertificateFile.");
            if (ForwardAuthenticator.TryParseUrl(fa.Url, out Uri? url) && url != null && url.Scheme == Uri.UriSchemeHttps)
            {
                string? fileProblem = OriginTls.Check(tls);
                if (fileProblem != null) errors.Add("Forward authentication Tls: " + fileProblem);
            }
        }

        #endregion

        #region Private-Methods

        private static void ValidateMatchNode(List<string> errors, string path, MatchExpression? node)
        {
            if (node == null)
            {
                errors.Add(path + ": an entry is null; give each entry exactly one of All, Any, Not, or Condition.");
                return;
            }

            int members = MatchExpressionEvaluator.MemberCount(node);
            if (members != 1)
            {
                errors.Add(path + ": " + (members == 0 ? "sets none" : "sets " + members) + " of All, Any, Not, and Condition; set exactly one.");
                return;
            }

            if (node.Condition != null)
            {
                MatchCondition c = node.Condition;
                string label = path + ".Condition (" + c.Source + (MatchConditionEvaluator.UsesName(c.Source) ? " '" + c.Name + "'" : "") + "):";
                ValidateCondition(errors, label, c, true);
                return;
            }

            if (node.Not != null)
            {
                ValidateMatchNode(errors, path + ".Not", node.Not);
                return;
            }

            string kind = node.All != null ? "All" : "Any";
            List<MatchExpression> children = node.All ?? node.Any!;
            if (children.Count == 0)
            {
                errors.Add(path + "." + kind + ": the group is empty; add at least one entry or remove the group.");
                return;
            }
            for (int i = 0; i < children.Count; i++)
                ValidateMatchNode(errors, path + "." + kind + "[" + i + "]", children[i]);
        }

        private static void ValidateCondition(List<string> errors, string label, MatchCondition c, bool inExpression)
        {
            // Flat MatchConditions keep their 7.3 messages ("<label> requires ..."); expression messages put a colon
            // after the path, so they all start with "Match." for the InvalidMatchExpression code.
            string prefix = label + " ";
            bool needsValue = c.Operator != MatchConditionOperatorEnum.Present && c.Operator != MatchConditionOperatorEnum.Absent;
            if (needsValue && c.Value == null) errors.Add(prefix + "requires a value for operator " + c.Operator + ".");
            if (c.Operator == MatchConditionOperatorEnum.Regex
                && !MatchConditionEvaluator.IsValidRegex(c.Value, inExpression, out string? regexError))
                errors.Add(prefix + "has an invalid regular expression: " + regexError);
            if (c.Operator == MatchConditionOperatorEnum.Cidr && c.Value != null
                && !MatchConditionEvaluator.IsValidCidrList(c.Value, out string? cidrError))
                errors.Add(prefix + "has an invalid address list: " + cidrError);
            if (c.Source == MatchConditionSourceEnum.Header && !IsToken(c.Name))
                errors.Add(prefix + "has an invalid header name.");
        }

        // 7.4.0: Action, Respond, and Redirect. Every message starts with the field name, which ConfigurationValidator maps
        // to InvalidEndpointAction.
        private static void ValidateEndpointAction(List<string> errors, IEndpointPolicies policies, HashSet<string>? bound)
        {
            if (!Enum.IsDefined(typeof(EndpointActionEnum), policies.Action))
            {
                errors.Add("Action '" + policies.Action + "' is not Proxy, Respond, or Redirect.");
                return;
            }
            if (policies.Action != EndpointActionEnum.Proxy && bound != null && bound.Count > 0)
                errors.Add("Action " + policies.Action + " answers without an origin, so the endpoint must not list origins (it lists "
                    + String.Join(", ", bound.OrderBy(o => o, StringComparer.Ordinal)) + "); remove them or use Action Proxy.");
            if (policies.Action == EndpointActionEnum.Redirect && policies.Redirect == null)
                errors.Add("Redirect is required when Action is Redirect.");

            if (policies.Respond != null) ValidateStaticResponse(errors, "Respond", policies.Respond);
            if (policies.Redirect != null) ValidateRedirect(errors, "Redirect", policies.Redirect);
        }

        private static void ValidateStaticResponse(List<string> errors, string label, StaticResponse respond)
        {
            CheckCount(errors, label + ".Headers", respond.Headers.Count, MaxStaticHeaders);
            if (respond.Body != null && respond.Body.Length > MaxStaticBodyLength)
                errors.Add(label + ".Body is longer than " + MaxStaticBodyLength + " characters.");
            if (!StaticResponseRenderer.ValidateTemplate(respond.Body, out string? unknown))
                errors.Add(label + ".Body uses unknown template variable '{" + unknown + "}'.");
            if (HasLineBreak(respond.ContentType) || !IsContentTypeValue(respond.ContentType))
                errors.Add(label + ".ContentType '" + respond.ContentType + "' is not a valid content type.");
            foreach (KeyValuePair<string, string> h in respond.Headers)
            {
                string headerLabel = label + ".Headers '" + h.Key + "'";
                if (!IsToken(h.Key)) errors.Add(headerLabel + " has an invalid header name.");
                else if (HeaderRuleApplier.IsProtected(h.Key)) errors.Add(headerLabel + " is a protected hop-by-hop or framing header.");
                else if (String.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) errors.Add(headerLabel + " cannot be set here; use " + label + ".ContentType.");
                if (HasLineBreak(h.Value)) errors.Add(headerLabel + " value must not contain line breaks.");
                if (!StaticResponseRenderer.ValidateTemplate(h.Value, out string? headerUnknown))
                    errors.Add(headerLabel + " uses unknown template variable '{" + headerUnknown + "}'.");
            }
        }

        private static void ValidateRedirect(List<string> errors, string label, RedirectResponse redirect)
        {
            int s = redirect.StatusCode;
            if (s != 301 && s != 302 && s != 303 && s != 307 && s != 308)
                errors.Add(label + ".StatusCode " + s + " is not a redirect status; use 301, 302, 303, 307, or 308.");
            string? locationError = StaticResponseRenderer.ValidateLocationTemplate(redirect.Location);
            if (locationError != null) errors.Add(label + "." + locationError);
            else if (!StaticResponseRenderer.ValidateTemplate(redirect.Location, out string? unknown))
                errors.Add(label + ".Location uses unknown template variable '{" + unknown + "}'.");
        }

        // 7.4.0: ResponseRules. Every message starts with ResponseRules, which ConfigurationValidator maps to
        // InvalidResponseRule.
        private static void ValidateResponseRules(List<string> errors, List<ResponseRule> rules)
        {
            CheckCount(errors, ResponseRulesField, rules.Count, MaxResponseRules);
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rules.Count; i++)
            {
                ResponseRule? rule = rules[i];
                string label = ResponseRulesField + "[" + i + "]" + (rule?.Name == null ? "" : " ('" + rule.Name + "')");
                if (rule == null)
                {
                    errors.Add(label + " is null.");
                    continue;
                }

                if (rule.Name != null)
                {
                    if (rule.Name.Length > MaxResponseRuleNameLength || !rule.Name.All(c => Char.IsAsciiLetterOrDigit(c) || c == '_' || c == '.' || c == '-'))
                        errors.Add(label + " Name must be 1 to " + MaxResponseRuleNameLength + " letters, digits, '_', '.', or '-'.");
                    else if (!names.Add(rule.Name))
                        errors.Add(label + " Name is used by another rule.");
                }

                ResponseRuleMatch m = rule.Match;
                if (!StatusCodeSet.TryParse(m.StatusCodes, out StatusCodeSet? statuses, out string? statusError))
                    errors.Add(label + " Match.StatusCodes: " + statusError);
                if (m.Header != null)
                {
                    if (!IsToken(m.Header)) errors.Add(label + " Match.Header '" + m.Header + "' is not a valid header name.");
                    if (m.Operator == MatchConditionOperatorEnum.In || m.Operator == MatchConditionOperatorEnum.Cidr || !Enum.IsDefined(typeof(MatchConditionOperatorEnum), m.Operator))
                        errors.Add(label + " Match.Operator " + m.Operator + " is not supported for response headers.");
                    else if (m.Operator != MatchConditionOperatorEnum.Present && m.Operator != MatchConditionOperatorEnum.Absent && m.Value == null)
                        errors.Add(label + " Match.Value is required for operator " + m.Operator + ".");
                    else if (m.Operator == MatchConditionOperatorEnum.Regex && !MatchConditionEvaluator.IsValidRegex(m.Value, true, out string? regexError))
                        errors.Add(label + " Match.Value is not a valid regular expression: " + regexError);
                }

                switch (rule.Action)
                {
                    case ResponseRuleActionEnum.Respond:
                        if (rule.Respond == null) errors.Add(label + " Respond is required for action Respond.");
                        break;
                    case ResponseRuleActionEnum.Redirect:
                        if (rule.Redirect == null) errors.Add(label + " Redirect is required for action Redirect.");
                        break;
                    case ResponseRuleActionEnum.Template:
                        if ((rule.Template == null || rule.Template.StatusCode == 0) && statuses != null && !statuses.IsWithin(400, 599))
                            errors.Add(label + " Template keeps the origin's status, so Match.StatusCodes must be within 400-599 (or set Template.StatusCode).");
                        break;
                    case ResponseRuleActionEnum.Forward:
                        if (rule.Forward == null || String.IsNullOrEmpty(rule.Forward.Origin))
                            errors.Add(label + " Forward.Origin is required for action Forward.");
                        if (rule.Forward?.Path != null)
                        {
                            string? pathError = StaticResponseRenderer.ValidatePathTemplate(rule.Forward.Path);
                            if (pathError != null) errors.Add(label + " Forward." + pathError);
                            else if (!StaticResponseRenderer.ValidateTemplate(rule.Forward.Path, out string? pathUnknown))
                                errors.Add(label + " Forward.Path uses unknown template variable '{" + pathUnknown + "}'.");
                        }
                        break;
                    default:
                        errors.Add(label + " Action '" + rule.Action + "' is not Respond, Redirect, Template, or Forward.");
                        break;
                }

                if (rule.Respond != null) ValidateStaticResponse(errors, label + " Respond", rule.Respond);
                if (rule.Redirect != null) ValidateRedirect(errors, label + " Redirect", rule.Redirect);
            }
        }

        private static bool HasLineBreak(string? value)
        {
            return value != null && (value.Contains('\r') || value.Contains('\n'));
        }

        // type/subtype with optional parameters; no wildcards.
        private static bool IsContentTypeValue(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return false;
            string media = value.Split(';')[0].Trim();
            int slash = media.IndexOf('/');
            return slash > 0 && slash < media.Length - 1 && IsToken(media.Substring(0, slash)) && IsToken(media.Substring(slash + 1)) && media.IndexOf('*') < 0;
        }

        private static void ValidateHooks(List<string> errors, EndpointHooksPolicy? hooks)
        {
            if (hooks == null) return;

            if (hooks.DecisionHandler != null && !EndpointHooksPolicy.IsValidKey(hooks.DecisionHandler))
                errors.Add("Hooks.DecisionHandler '" + hooks.DecisionHandler + "' is not valid; " + HookKeyRules.Description + ".");
            if (hooks.WebSocketInterceptor != null && !EndpointHooksPolicy.IsValidKey(hooks.WebSocketInterceptor))
                errors.Add("Hooks.WebSocketInterceptor '" + hooks.WebSocketInterceptor + "' is not valid; " + HookKeyRules.Description + ".");

            ValidateHookRoutes(errors, "Hooks.DecisionBodyRoutes", hooks.DecisionBodyRoutes);

            // SB-12 (7.3.0): a request body filter is chosen by the decision, so it needs a decision handler.
            if (hooks.RequestBodyFilter && hooks.DecisionHandler == null)
                errors.Add("Hooks.RequestBodyFilter needs Hooks.DecisionHandler: the decision hook asks for the filter.");
            ValidateHookRoutes(errors, "Hooks.RequestBodyFilterRoutes", hooks.RequestBodyFilterRoutes);

            errors.AddRange(GatewayResponseModeRule.Validate(hooks.ResponseModeRules, ResponseModeRulesField));
        }

        // Route patterns by HTTP method (Hooks.DecisionBodyRoutes, Hooks.RequestBodyFilterRoutes): valid methods, patterns in
        // the endpoint route syntax, at most MaxDecisionBodyRoutes in all.
        private static void ValidateHookRoutes(List<string> errors, string field, Dictionary<string, List<string>> routes)
        {
            int patterns = 0;
            foreach (KeyValuePair<string, List<string>> kvp in routes)
            {
                if (!IsToken(kvp.Key))
                    errors.Add(field + " method '" + kvp.Key + "' is not a valid HTTP method.");
                if (kvp.Value == null) continue;
                foreach (string pattern in kvp.Value)
                {
                    patterns++;
                    if (String.IsNullOrWhiteSpace(pattern) || !pattern.StartsWith("/", StringComparison.Ordinal))
                    {
                        errors.Add(field + " " + kvp.Key + " pattern '" + pattern + "' must start with '/'.");
                        continue;
                    }
                    if (!RouteMatcher.TryParsePattern(pattern, out _, out string patternError))
                        errors.Add(field + " " + kvp.Key + " pattern '" + pattern + "' is invalid: " + patternError);
                }
            }
            CheckCount(errors, field, patterns, MaxDecisionBodyRoutes);
        }

        private static bool IsBase64(string value)
        {
            try
            {
                Convert.FromBase64String(value);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static void CheckCount(List<string> errors, string field, int count, int max)
        {
            if (count > max) errors.Add(field + " has " + count + " entries; the maximum is " + max + ".");
        }

        // A DNS name: labels of 1 to 63 letters, digits, '-' and '_' (SRV owner names use '_service._proto'), at most 253
        // characters in all.
        private static bool IsDnsName(string name)
        {
            if (name.Length == 0 || name.Length > 253) return false;
            foreach (string label in name.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63) return false;
                foreach (char c in label)
                {
                    bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                    if (!ok) return false;
                }
            }
            return true;
        }

        private static void CheckCorsCounts(List<string> errors, string label, CorsPolicy? cors)
        {
            if (cors == null) return;
            CheckCount(errors, label + ".AllowedOrigins", cors.AllowedOrigins.Count, MaxCorsListEntries);
            CheckCount(errors, label + ".AllowedMethods", cors.AllowedMethods.Count, MaxCorsListEntries);
            CheckCount(errors, label + ".AllowedHeaders", cors.AllowedHeaders.Count, MaxCorsListEntries);
            CheckCount(errors, label + ".ExposedHeaders", cors.ExposedHeaders.Count, MaxCorsListEntries);
        }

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
