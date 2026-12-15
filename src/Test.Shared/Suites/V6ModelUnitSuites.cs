namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;

    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Network-free unit tests for the v6 policy models: defaults and clamping, validation, JSON cloning and
    /// signatures, OpenAPI schema generation, health probe evaluation, and transport helpers.
    /// </summary>
    public static class V6ModelUnitSuites
    {
        private const string ValidatorSuite = "V6Unit_PolicyValidator";
        private const string SerializationSuite = "V6Unit_PolicySerialization";
        private const string ModelsSuite = "V6Unit_PolicyModels";
        private const string SchemaSuite = "V6Unit_PolicySchema";
        private const string ProbeSuite = "V6Unit_HealthProbe";
        private const string TransportSuite = "V6Unit_Transport";

        private const string LongKey = "sk_live_0123456789abcdef";
        private const string Secret = "0123456789abcdef0123456789abcdef-hmac-secret";

        /// <summary>
        /// All suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    ValidatorSuiteDescriptor(),
                    SerializationSuiteDescriptor(),
                    ModelsSuiteDescriptor(),
                    SchemaSuiteDescriptor(),
                    ProbeSuiteDescriptor(),
                    TransportSuiteDescriptor()
                };
            }
        }

        #region Shared-Fixtures

        /// <summary>
        /// Populate every endpoint policy field with a non-default value. The result is valid for endpoints
        /// bound to origins <c>o1</c> and <c>o2</c>.
        /// </summary>
        /// <param name="target">Target to populate.</param>
        internal static void PopulateEndpoint(IEndpointPolicies target)
        {
            target.Hosts = new List<string> { "api.example.com", "*.example.org" };
            target.MatchConditions = new List<MatchCondition>
            {
                new MatchCondition(MatchConditionSourceEnum.Header, "x-tenant", MatchConditionOperatorEnum.In, "acme,globex") { IgnoreCase = true },
                new MatchCondition(MatchConditionSourceEnum.Cookie, "beta", MatchConditionOperatorEnum.Present),
                new MatchCondition(MatchConditionSourceEnum.Query, "v", MatchConditionOperatorEnum.Regex, "^2")
            };
            target.HeaderRules = new List<HeaderRule>
            {
                new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "x-request-tag", "{client_ip}"),
                new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Remove, "x-sb-origin-id"),
                new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Add, "x-added", "1")
            };
            target.RateLimit = new RateLimitPolicy
            {
                Enabled = true,
                PermitLimit = 50,
                WindowSeconds = 10,
                Burst = 75,
                KeySource = RequestKeySourceEnum.Header,
                KeyName = "x-client",
                IncludeHeaders = false
            };
            target.Cors = new CorsPolicy
            {
                Enabled = true,
                AllowedOrigins = new List<string> { "https://app.example.com" },
                AllowedMethods = new List<string> { "GET", "POST" },
                AllowedHeaders = new List<string> { "x-a" },
                ExposedHeaders = new List<string> { "x-b" },
                AllowCredentials = true,
                MaxAgeSeconds = 120
            };
            target.Affinity = new AffinityPolicy
            {
                KeySource = RequestKeySourceEnum.Cookie,
                KeyName = "sid",
                Cookie = new AffinityCookieSettings
                {
                    Enabled = true,
                    Name = "aff",
                    TtlSeconds = 3600,
                    Path = "/api",
                    Secure = true,
                    HttpOnly = false,
                    SameSite = "Strict"
                }
            };
            target.Authentication = new EndpointAuthenticationPolicy
            {
                ApiKey = new ApiKeyAuthSettings
                {
                    Enabled = true,
                    HeaderName = "x-key",
                    QueryParameter = "key",
                    Keys = new List<StaticApiKey>
                    {
                        new StaticApiKey("svc", LongKey) { Active = false },
                        new StaticApiKey { Name = "hashed", KeySha256 = ApiKeyAuthenticator.HashKey("another-long-key-123") }
                    },
                    UseCredentialStore = false,
                    StripFromRequest = false
                },
                Jwt = new JwtAuthSettings
                {
                    Enabled = true,
                    JwksUrl = "https://idp.example.com/jwks",
                    SigningKey = Secret,
                    ValidIssuers = new List<string> { "https://idp.example.com" },
                    ValidAudiences = new List<string> { "api://orders" },
                    RequiredClaims = new Dictionary<string, string> { ["scope"] = "orders:read" },
                    ClockSkewSeconds = 5,
                    IdentityClaim = "email",
                    ForwardClaims = new Dictionary<string, string> { ["sub"] = "x-user-id" },
                    JwksRefreshSeconds = 120,
                    AllowedAlgorithms = new List<string> { "RS256" }
                },
                InvokeCallback = true
            };
            target.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "10.0.0.0/8", "2001:db8::/32" } };
            target.Maintenance = new MaintenancePolicy { Enabled = true, StatusCode = 418, ContentType = "text/plain", Body = "down {request_id}", RetryAfterSeconds = 120 };
            target.RetryPolicy = new RetryPolicy
            {
                RetryOnStatusCodes = new List<int> { 502, 503 },
                BackoffBaseMs = 50,
                BackoffMaxMs = 500,
                Jitter = false,
                BudgetPercent = 20,
                BudgetMinRetries = 7,
                BudgetWindowSeconds = 30,
                RespectRetryAfter = false,
                MaxRetryAfterMs = 900
            };
            target.Timeouts = new TimeoutPolicy { ConnectTimeoutMs = 1500, ResponseHeadersTimeoutMs = 2500, IdleTimeoutMs = 3500 };
            target.Compression = new CompressionPolicy
            {
                Enabled = true,
                Encodings = new List<CompressionEncodingEnum> { CompressionEncodingEnum.Gzip, CompressionEncodingEnum.Deflate },
                Level = CompressionLevelEnum.SmallestSize,
                MinSizeBytes = 2048,
                ContentTypes = new List<string> { "application/json", "text/*" },
                CompressStreaming = false
            };
            target.PinningRules = new List<PinningRule>
            {
                new PinningRule
                {
                    Enabled = false,
                    Name = "beta",
                    KeySource = RequestKeySourceEnum.Header,
                    KeyName = "x-tenant",
                    Values = new List<string> { "acme", "globex" },
                    Origin = "o2",
                    Fallback = PinningFallbackEnum.Reject
                }
            };
        }

        /// <summary>
        /// Assert that every endpoint policy field carries the values set by <see cref="PopulateEndpoint"/>.
        /// </summary>
        /// <param name="p">Policies to check.</param>
        /// <param name="label">Context label.</param>
        internal static void AssertEndpoint(IEndpointPolicies p, string label)
        {
            Check.Equal("api.example.com|*.example.org", String.Join("|", p.Hosts), label + " Hosts");

            Check.Equal(3, p.MatchConditions.Count, label + " MatchConditions count");
            MatchCondition m0 = p.MatchConditions[0];
            Check.True(m0.Source == MatchConditionSourceEnum.Header && m0.Name == "x-tenant" && m0.Operator == MatchConditionOperatorEnum.In && m0.Value == "acme,globex" && m0.IgnoreCase, label + " MatchConditions[0]");
            MatchCondition m1 = p.MatchConditions[1];
            Check.True(m1.Source == MatchConditionSourceEnum.Cookie && m1.Name == "beta" && m1.Operator == MatchConditionOperatorEnum.Present && m1.Value == null && !m1.IgnoreCase, label + " MatchConditions[1]");
            MatchCondition m2 = p.MatchConditions[2];
            Check.True(m2.Source == MatchConditionSourceEnum.Query && m2.Operator == MatchConditionOperatorEnum.Regex && m2.Value == "^2", label + " MatchConditions[2]");

            Check.Equal(3, p.HeaderRules.Count, label + " HeaderRules count");
            Check.True(p.HeaderRules[0].Phase == HeaderRulePhaseEnum.Request && p.HeaderRules[0].Action == HeaderRuleActionEnum.Set && p.HeaderRules[0].Name == "x-request-tag" && p.HeaderRules[0].Value == "{client_ip}", label + " HeaderRules[0]");
            Check.True(p.HeaderRules[1].Phase == HeaderRulePhaseEnum.Response && p.HeaderRules[1].Action == HeaderRuleActionEnum.Remove && p.HeaderRules[1].Name == "x-sb-origin-id" && p.HeaderRules[1].Value == null, label + " HeaderRules[1]");
            Check.True(p.HeaderRules[2].Action == HeaderRuleActionEnum.Add && p.HeaderRules[2].Value == "1", label + " HeaderRules[2]");

            RateLimitPolicy r = p.RateLimit;
            Check.True(r.Enabled && r.PermitLimit == 50 && r.WindowSeconds == 10 && r.Burst == 75 && r.KeySource == RequestKeySourceEnum.Header && r.KeyName == "x-client" && !r.IncludeHeaders, label + " RateLimit");

            CorsPolicy? c = p.Cors;
            Check.True(c != null, label + " Cors present");
            Check.True(c!.Enabled && c.AllowCredentials && c.MaxAgeSeconds == 120, label + " Cors scalars");
            Check.Equal("https://app.example.com", String.Join("|", c.AllowedOrigins), label + " Cors origins");
            Check.Equal("GET|POST", String.Join("|", c.AllowedMethods), label + " Cors methods");
            Check.Equal("x-a", String.Join("|", c.AllowedHeaders), label + " Cors headers");
            Check.Equal("x-b", String.Join("|", c.ExposedHeaders), label + " Cors exposed");

            AffinityPolicy a = p.Affinity;
            Check.True(a.KeySource == RequestKeySourceEnum.Cookie && a.KeyName == "sid", label + " Affinity key");
            AffinityCookieSettings ac = a.Cookie;
            Check.True(ac.Enabled && ac.Name == "aff" && ac.TtlSeconds == 3600 && ac.Path == "/api" && ac.Secure && !ac.HttpOnly && ac.SameSite == "Strict", label + " Affinity cookie");

            ApiKeyAuthSettings k = p.Authentication.ApiKey;
            Check.True(k.Enabled && k.HeaderName == "x-key" && k.QueryParameter == "key" && !k.UseCredentialStore && !k.StripFromRequest, label + " ApiKey scalars");
            Check.Equal(2, k.Keys.Count, label + " ApiKey keys count");
            Check.True(k.Keys[0].Name == "svc" && k.Keys[0].Key == LongKey && !k.Keys[0].Active && k.Keys[0].KeySha256 == null, label + " ApiKey key[0]");
            Check.True(k.Keys[1].Name == "hashed" && k.Keys[1].Key == null && k.Keys[1].Active && k.Keys[1].KeySha256 == ApiKeyAuthenticator.HashKey("another-long-key-123"), label + " ApiKey key[1]");

            JwtAuthSettings j = p.Authentication.Jwt;
            Check.True(j.Enabled && j.JwksUrl == "https://idp.example.com/jwks" && j.SigningKey == Secret && j.ClockSkewSeconds == 5 && j.IdentityClaim == "email" && j.JwksRefreshSeconds == 120, label + " Jwt scalars");
            Check.Equal("https://idp.example.com", String.Join("|", j.ValidIssuers), label + " Jwt issuers");
            Check.Equal("api://orders", String.Join("|", j.ValidAudiences), label + " Jwt audiences");
            Check.True(j.RequiredClaims.Count == 1 && j.RequiredClaims["scope"] == "orders:read", label + " Jwt required claims");
            Check.True(j.ForwardClaims.Count == 1 && j.ForwardClaims["sub"] == "x-user-id", label + " Jwt forward claims");
            Check.Equal("RS256", String.Join("|", j.AllowedAlgorithms), label + " Jwt algorithms");
            Check.True(p.Authentication.InvokeCallback, label + " InvokeCallback");
            Check.True(p.Authentication.AnyBuiltInEnabled, label + " AnyBuiltInEnabled");

            Check.True(p.IpFilter.Enabled && p.IpFilter.Mode == IpFilterModeEnum.Deny && String.Join("|", p.IpFilter.Cidrs) == "10.0.0.0/8|2001:db8::/32", label + " IpFilter");
            MaintenancePolicy mt = p.Maintenance;
            Check.True(mt.Enabled && mt.StatusCode == 418 && mt.ContentType == "text/plain" && mt.Body == "down {request_id}" && mt.RetryAfterSeconds == 120, label + " Maintenance");

            RetryPolicy rp = p.RetryPolicy;
            Check.Equal("502|503", String.Join("|", rp.RetryOnStatusCodes), label + " Retry codes");
            Check.True(rp.BackoffBaseMs == 50 && rp.BackoffMaxMs == 500 && !rp.Jitter && rp.BudgetPercent == 20 && rp.BudgetMinRetries == 7 && rp.BudgetWindowSeconds == 30 && !rp.RespectRetryAfter && rp.MaxRetryAfterMs == 900, label + " Retry scalars");

            Check.True(p.Timeouts.ConnectTimeoutMs == 1500 && p.Timeouts.ResponseHeadersTimeoutMs == 2500 && p.Timeouts.IdleTimeoutMs == 3500, label + " Timeouts");

            CompressionPolicy cp = p.Compression;
            Check.True(cp.Enabled && String.Join("|", cp.Encodings) == "Gzip|Deflate" && cp.Level == CompressionLevelEnum.SmallestSize
                && cp.MinSizeBytes == 2048 && String.Join("|", cp.ContentTypes) == "application/json|text/*" && !cp.CompressStreaming, label + " Compression");

            Check.Equal(1, p.PinningRules.Count, label + " Pinning count");
            PinningRule pr = p.PinningRules[0];
            Check.True(!pr.Enabled && pr.Name == "beta" && pr.KeySource == RequestKeySourceEnum.Header && pr.KeyName == "x-tenant" && String.Join("|", pr.Values) == "acme|globex" && pr.Origin == "o2" && pr.Fallback == PinningFallbackEnum.Reject, label + " Pinning rule");
        }

        /// <summary>
        /// Assert that every endpoint policy field has its default value.
        /// </summary>
        /// <param name="p">Policies to check.</param>
        /// <param name="label">Context label.</param>
        internal static void AssertEndpointDefaults(IEndpointPolicies p, string label)
        {
            Check.Equal(EndpointPolicySet.ToJson(new EndpointPolicySet()), EndpointPolicySet.ToJson(p), label + " equals default policies");
            Check.True(p.Cors == null, label + " Cors inherits");
            Check.Equal(0, p.Hosts.Count, label + " no hosts");
            Check.False(p.RateLimit.Enabled, label + " rate limit disabled");
            Check.False(p.Authentication.AnyBuiltInEnabled, label + " no built-in auth");
        }

        /// <summary>
        /// Populate every origin policy field with a non-default value.
        /// </summary>
        /// <param name="target">Target to populate.</param>
        internal static void PopulateOrigin(IOriginPolicies target)
        {
            target.HealthCheckRules = new HealthCheckRules
            {
                ExpectedStatusCodes = "200-299,301",
                BodyContains = "ok",
                Headers = new Dictionary<string, string> { ["x-probe"] = "1" },
                HostHeader = "health.example.com",
                Port = 8443,
                TimeoutMs = 2500
            };
            target.Connection = new OriginConnectionSettings { DnsRefreshSeconds = 60, IdleConnectionSeconds = 30, MaxConnections = 64 };
        }

        /// <summary>
        /// Assert that every origin policy field carries the values set by <see cref="PopulateOrigin"/>.
        /// </summary>
        /// <param name="p">Policies to check.</param>
        /// <param name="label">Context label.</param>
        internal static void AssertOrigin(IOriginPolicies p, string label)
        {
            HealthCheckRules h = p.HealthCheckRules;
            Check.True(h.ExpectedStatusCodes == "200-299,301" && h.BodyContains == "ok" && h.HostHeader == "health.example.com" && h.Port == 8443 && h.TimeoutMs == 2500, label + " health scalars");
            Check.True(h.Headers.Count == 1 && h.Headers["x-probe"] == "1", label + " health headers");
            Check.True(p.Connection.DnsRefreshSeconds == 60 && p.Connection.IdleConnectionSeconds == 30 && p.Connection.MaxConnections == 64, label + " connection");
        }

        /// <summary>
        /// Assert that every origin policy field has its default value.
        /// </summary>
        /// <param name="p">Policies to check.</param>
        /// <param name="label">Context label.</param>
        internal static void AssertOriginDefaults(IOriginPolicies p, string label)
        {
            Check.Equal(OriginPolicySet.ToJson(new OriginPolicySet()), OriginPolicySet.ToJson(p), label + " equals default policies");
            Check.True(p.HealthCheckRules.ExpectedStatusCodes == null && p.Connection.DnsRefreshSeconds == 300, label + " spot check");
        }

        #endregion

        #region Policy-Validator

        /// <summary>
        /// Policy validator suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ValidatorSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(ValidatorSuite, "NullThrows", "ValidateEndpoint and ValidateOrigin throw for null", () =>
                {
                    Check.Throws<ArgumentNullException>(() => PolicyValidator.ValidateEndpoint(null!), "endpoint");
                    Check.Throws<ArgumentNullException>(() => PolicyValidator.ValidateOrigin(null!), "origin");
                }),
                C(ValidatorSuite, "DefaultsValid", "Default endpoint, origin, and global policies are valid", () =>
                {
                    NoErrors(PolicyValidator.ValidateEndpoint(new EndpointPolicySet()), "endpoint");
                    NoErrors(PolicyValidator.ValidateEndpoint(new ApiEndpoint(), new List<string>()), "live endpoint");
                    NoErrors(PolicyValidator.ValidateOrigin(new OriginPolicySet()), "origin");
                    NoErrors(PolicyValidator.ValidateGlobal(new ForwardingSettings(), new CorsPolicy(), new List<ErrorResponseTemplate>()), "global");
                    NoErrors(PolicyValidator.ValidateGlobal(null, null, null), "global nulls");
                }),
                C(ValidatorSuite, "FullComplexValid", "A fully populated complex configuration produces zero errors", () =>
                {
                    EndpointPolicySet ep = new EndpointPolicySet();
                    PopulateEndpoint(ep);
                    NoErrors(PolicyValidator.ValidateEndpoint(ep, new List<string> { "o1", "o2" }), "endpoint");
                    NoErrors(PolicyValidator.ValidateEndpoint(ep), "endpoint without bound list");
                    OriginPolicySet o = new OriginPolicySet();
                    PopulateOrigin(o);
                    NoErrors(PolicyValidator.ValidateOrigin(o), "origin");
                    ForwardingSettings fwd = new ForwardingSettings { TrustedProxies = new List<string> { "10.0.0.0/8", "192.168.1.1", "::1", "fd00::/8" } };
                    List<ErrorResponseTemplate> templates = new List<ErrorResponseTemplate>
                    {
                        new ErrorResponseTemplate(404, "application/json", "{\"s\":{status},\"e\":\"{error}\",\"m\":\"{message}\",\"d\":\"{description}\",\"r\":\"{request_id}\",\"h\":\"{header:x-a}\"}"),
                        new ErrorResponseTemplate(503, "text/plain", "{method} {path}")
                    };
                    NoErrors(PolicyValidator.ValidateGlobal(fwd, ep.Cors, templates), "global");
                }),
                C(ValidatorSuite, "Hosts", "Hosts accept exact names, '*', '*.domain', and IPs; reject malformed patterns", () =>
                {
                    foreach (string good in new[] { "api.example.com", "*", "*.example.com", "localhost", "127.0.0.1", "API.Example.COM", "[::1]" })
                        NoErrors(Endpoint(p => p.Hosts.Add(good)), "host " + good);
                    foreach (string bad in new[] { "", " ", "bad host", "*.*.example.com", "api.*.com", "example.com/path", "*." })
                        HasError(Endpoint(p => p.Hosts.Add(bad)), "Host '" + bad + "' is not valid", "host " + bad);
                }),
                C(ValidatorSuite, "MatchValueRequired", "Match conditions require a value except for Present and Absent", () =>
                {
                    HasError(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "x-a", MatchConditionOperatorEnum.Equals))), "requires a value for operator Equals", "equals without value");
                    foreach (MatchConditionOperatorEnum op in new[] { MatchConditionOperatorEnum.NotEquals, MatchConditionOperatorEnum.Prefix, MatchConditionOperatorEnum.Suffix, MatchConditionOperatorEnum.Contains, MatchConditionOperatorEnum.In })
                        HasError(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Query, "q", op))), "requires a value for operator " + op, op.ToString());
                    NoErrors(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "x-a", MatchConditionOperatorEnum.Present))), "present");
                    NoErrors(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Cookie, "c", MatchConditionOperatorEnum.Absent))), "absent");
                    NoErrors(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "x-a", MatchConditionOperatorEnum.Equals, ""))), "empty string value allowed");
                }),
                C(ValidatorSuite, "MatchRegex", "Regex match conditions must compile", () =>
                {
                    HasError(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "x-a", MatchConditionOperatorEnum.Regex, "(unclosed"))), "invalid regular expression", "bad regex");
                    HasError(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "x-a", MatchConditionOperatorEnum.Regex))), "Regex value is required", "null regex");
                    NoErrors(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "x-a", MatchConditionOperatorEnum.Regex, "^v[0-9]+$"))), "good regex");
                }),
                C(ValidatorSuite, "MatchHeaderName", "Header match conditions need a valid header name; query and cookie names are not checked", () =>
                {
                    HasError(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "bad name", MatchConditionOperatorEnum.Present))), "has an invalid header name", "header with space");
                    HasError(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "x:a", MatchConditionOperatorEnum.Present))), "has an invalid header name", "header with colon");
                    NoErrors(Endpoint(p => p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Query, "a b", MatchConditionOperatorEnum.Present))), "query name not token-checked");
                }),
                C(ValidatorSuite, "MatchLabelNumbering", "Match condition errors name the 1-based index, source, and name", () =>
                {
                    List<string> errors = Endpoint(p =>
                    {
                        p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Header, "x-ok", MatchConditionOperatorEnum.Present));
                        p.MatchConditions.Add(new MatchCondition(MatchConditionSourceEnum.Query, "q", MatchConditionOperatorEnum.Equals));
                    });
                    HasError(errors, "Match condition 2 (Query 'q')", "label");
                }),
                C(ValidatorSuite, "HeaderRuleName", "Header rules need a valid header name", () =>
                {
                    HasError(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "bad name", "v"))), "has an invalid header name", "space");
                    HasError(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "x(y)", "v"))), "has an invalid header name", "parens");
                    NoErrors(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "X-Good_Header.1", "v"))), "good");
                }),
                C(ValidatorSuite, "HeaderRuleProtected", "Header rules cannot target protected hop-by-hop or framing headers", () =>
                {
                    foreach (string name in new[] { "Connection", "content-length", "Keep-Alive", "proxy-connection", "TE", "trailer", "Transfer-Encoding", "upgrade" })
                        HasError(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Remove, name))), "targets a protected hop-by-hop or framing header", name);
                    NoErrors(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Remove, "server"))), "server allowed");
                }),
                C(ValidatorSuite, "HeaderRuleTemplate", "Set/Add values must use known template variables; Remove values are not checked", () =>
                {
                    HasError(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "x-a", "{bogus}"))), "uses unknown template variable '{bogus}'", "set");
                    HasError(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Add, "x-a", "{status}"))), "unknown template variable '{status}'", "error-only variable not allowed in header rules");
                    NoErrors(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Remove, "x-a", "{bogus}"))), "remove");
                    NoErrors(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "x-a", "{client_ip} {header:x-b} {query:q} {cookie:c} {route:id} {route.id} {timestamp} {IDENTITY}"))), "known variables");
                }),
                C(ValidatorSuite, "HeaderRuleLineBreaks", "Header rule values must not contain CR or LF", () =>
                {
                    HasError(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "x-a", "a\r\nb"))), "value must not contain line breaks", "crlf");
                    HasError(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Set, "x-a", "a\nb"))), "value must not contain line breaks", "lf");
                    HasError(Endpoint(p => p.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Request, HeaderRuleActionEnum.Remove, "x-a", "a\rb"))), "value must not contain line breaks", "even for remove");
                }),
                C(ValidatorSuite, "RateLimitKeySource", "Rate limit key sources that read the request require a valid KeyName", () =>
                {
                    foreach (RequestKeySourceEnum src in new[] { RequestKeySourceEnum.Header, RequestKeySourceEnum.Cookie, RequestKeySourceEnum.Query, RequestKeySourceEnum.RouteParameter })
                        HasError(Endpoint(p => { p.RateLimit.KeySource = src; p.RateLimit.KeyName = " "; }), "Rate limit key source " + src + " requires KeyName", src.ToString());
                    HasError(Endpoint(p => { p.RateLimit.KeySource = RequestKeySourceEnum.Header; p.RateLimit.KeyName = "bad name"; }), "Rate limit KeyName 'bad name' is not a valid header name", "header token");
                    HasError(Endpoint(p => { p.RateLimit.KeySource = RequestKeySourceEnum.Cookie; p.RateLimit.KeyName = "a;b"; }), "is not a valid cookie name", "cookie token");
                    NoErrors(Endpoint(p => { p.RateLimit.KeySource = RequestKeySourceEnum.Query; p.RateLimit.KeyName = "a b"; }), "query names not token-checked");
                    NoErrors(Endpoint(p => { p.RateLimit.KeySource = RequestKeySourceEnum.Header; p.RateLimit.KeyName = " x-client "; }), "trimmed header name");
                    foreach (RequestKeySourceEnum src in new[] { RequestKeySourceEnum.ClientIp, RequestKeySourceEnum.AuthIdentity, RequestKeySourceEnum.Global })
                        NoErrors(Endpoint(p => { p.RateLimit.KeySource = src; p.RateLimit.KeyName = null; }), src + " needs no KeyName");
                }),
                C(ValidatorSuite, "Cors", "Endpoint CORS policies are validated", () =>
                {
                    HasError(Endpoint(p => p.Cors = new CorsPolicy { AllowCredentials = true, AllowedOrigins = new List<string> { "*" } }), "AllowCredentials cannot be combined with the '*' origin", "credentials with star");
                    HasError(Endpoint(p => p.Cors = new CorsPolicy { AllowedOrigins = new List<string> { " " } }), "AllowedOrigins contains an empty entry", "empty origin");
                    HasError(Endpoint(p => p.Cors = new CorsPolicy { AllowedOrigins = new List<string> { "app.example.com" } }), "must include a scheme", "no scheme");
                    HasError(Endpoint(p => p.Cors = new CorsPolicy { AllowedOrigins = new List<string> { "https://*.*.example.com" } }), "at most one leading-label wildcard", "two wildcards");
                    HasError(Endpoint(p => p.Cors = new CorsPolicy { AllowedOrigins = new List<string> { "https://*example.com" } }), "at most one leading-label wildcard", "wildcard without a label dot");
                    NoErrors(Endpoint(p => p.Cors = new CorsPolicy { AllowedOrigins = new List<string> { "*" } }), "star alone");
                    NoErrors(Endpoint(p => p.Cors = new CorsPolicy { AllowCredentials = true, AllowedOrigins = new List<string> { "https://*.example.com", "http://localhost:3000" } }), "wildcard subdomain with credentials");
                    NoErrors(Endpoint(p => p.Cors = null), "inherit");
                }),
                C(ValidatorSuite, "AffinityKeySource", "Affinity rejects Global and validates request-reading key sources", () =>
                {
                    HasError(Endpoint(p => p.Affinity.KeySource = RequestKeySourceEnum.Global), "Affinity key source 'Global' is not supported", "global");
                    HasError(Endpoint(p => p.Affinity.KeySource = RequestKeySourceEnum.Header), "Affinity key source Header requires KeyName", "header without name");
                    HasError(Endpoint(p => { p.Affinity.KeySource = RequestKeySourceEnum.Cookie; p.Affinity.KeyName = "bad name"; }), "Affinity KeyName 'bad name' is not a valid cookie name", "bad cookie name");
                    NoErrors(Endpoint(p => p.Affinity.KeySource = null), "null source");
                    NoErrors(Endpoint(p => p.Affinity.KeySource = RequestKeySourceEnum.ClientIp), "client ip");
                    NoErrors(Endpoint(p => { p.Affinity.KeySource = RequestKeySourceEnum.RouteParameter; p.Affinity.KeyName = "tenant"; }), "route parameter");
                }),
                C(ValidatorSuite, "AffinityCookieName", "An enabled affinity cookie needs a valid cookie name", () =>
                {
                    HasError(Endpoint(p => { p.Affinity.Cookie.Enabled = true; p.Affinity.Cookie.Name = "bad name"; }), "Affinity cookie name 'bad name' is not a valid cookie name", "space");
                    HasError(Endpoint(p => { p.Affinity.Cookie.Enabled = true; p.Affinity.Cookie.Name = "a=b"; }), "is not a valid cookie name", "equals");
                    NoErrors(Endpoint(p => { p.Affinity.Cookie.Enabled = false; p.Affinity.Cookie.Name = "bad name"; }), "disabled cookie not checked");
                    NoErrors(Endpoint(p => p.Affinity.Cookie.Enabled = true), "default name valid");
                }),
                C(ValidatorSuite, "ApiKeyHeaderName", "Enabled API key auth needs a valid header name", () =>
                {
                    HasError(Endpoint(p => { p.Authentication.ApiKey.Enabled = true; p.Authentication.ApiKey.HeaderName = "x api"; }), "API key header name 'x api' is not valid", "space");
                    NoErrors(Endpoint(p => { p.Authentication.ApiKey.Enabled = false; p.Authentication.ApiKey.HeaderName = "x api"; }), "disabled not checked");
                    NoErrors(Endpoint(p => p.Authentication.ApiKey.Enabled = true), "defaults valid (credential store on)");
                }),
                C(ValidatorSuite, "ApiKeyKeys", "Static keys need Key or a valid KeySha256 and plaintext keys need 16+ characters", () =>
                {
                    HasError(Endpoint(p => ApiKeys(p, new StaticApiKey { Name = "empty" })), "API key 1 ('empty') needs Key or KeySha256", "neither");
                    HasError(Endpoint(p => ApiKeys(p, new StaticApiKey { Name = "h", KeySha256 = "abc" })), "API key 1 ('h') KeySha256 must be 64 hexadecimal characters", "bad hash");
                    HasError(Endpoint(p => ApiKeys(p, new StaticApiKey("ok", LongKey), new StaticApiKey("short", "123456789012345"))), "API key 2 ('short') must be at least 16 characters", "15 chars");
                    NoErrors(Endpoint(p => ApiKeys(p, new StaticApiKey("ok", "1234567890123456"))), "16 chars");
                    NoErrors(Endpoint(p => ApiKeys(p, new StaticApiKey { Name = "h", KeySha256 = ApiKeyAuthenticator.HashKey("x").ToUpperInvariant() })), "uppercase hash");
                    NoErrors(Endpoint(p => { ApiKeys(p, new StaticApiKey { Name = "e" }); p.Authentication.ApiKey.Enabled = false; }), "disabled not checked");
                }),
                C(ValidatorSuite, "ApiKeyNoSource", "API key auth with no keys and no credential store is rejected", () =>
                {
                    HasError(Endpoint(p => { p.Authentication.ApiKey.Enabled = true; p.Authentication.ApiKey.UseCredentialStore = false; }), "no keys are configured and the credential store is disabled", "no source");
                    NoErrors(Endpoint(p => { ApiKeys(p, new StaticApiKey("k", LongKey)); p.Authentication.ApiKey.UseCredentialStore = false; }), "static keys only");
                }),
                C(ValidatorSuite, "JwtKeySource", "Enabled JWT needs JwksUrl or SigningKey", () =>
                {
                    HasError(Endpoint(p => p.Authentication.Jwt.Enabled = true), "JWT authentication requires JwksUrl or SigningKey", "none");
                    NoErrors(Endpoint(p => p.Authentication.Jwt.Enabled = false), "disabled");
                    NoErrors(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.JwksUrl = "http://idp.internal/jwks"; }), "http jwks");
                    NoErrors(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = Secret; }), "secret");
                }),
                C(ValidatorSuite, "JwtJwksUrl", "JwksUrl must be an absolute http or https URL", () =>
                {
                    foreach (string bad in new[] { "/jwks", "ftp://idp/jwks", "not a url", "file:///etc/jwks" })
                        HasError(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.JwksUrl = bad; }), "JWT JwksUrl must be an absolute http or https URL", bad);
                    NoErrors(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.JwksUrl = "https://idp.example.com:8443/.well-known/jwks.json"; }), "https");
                }),
                C(ValidatorSuite, "JwtSigningKey", "SigningKey must decode and be at least 32 bytes", () =>
                {
                    HasError(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = "base64:%%%"; }), "JWT SigningKey is not valid Base64", "bad base64");
                    HasError(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = new string('a', 31); }), "JWT SigningKey must be at least 32 bytes", "31 bytes");
                    HasError(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = "base64:" + Convert.ToBase64String(new byte[16]); }), "must be at least 32 bytes", "16 decoded bytes");
                    NoErrors(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = new string('a', 32); }), "32 bytes");
                    NoErrors(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = "base64:" + Convert.ToBase64String(new byte[32]); }), "32 decoded bytes");
                }),
                C(ValidatorSuite, "JwtAlgNone", "The 'none' algorithm cannot be allowed (any case)", () =>
                {
                    HasError(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = Secret; p.Authentication.Jwt.AllowedAlgorithms = new List<string> { "HS256", "NONE" }; }), "JWT algorithm 'none' cannot be allowed", "none");
                    NoErrors(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = Secret; p.Authentication.Jwt.AllowedAlgorithms = new List<string> { "HS256", "RS256" }; }), "real algorithms");
                }),
                C(ValidatorSuite, "JwtForwardClaims", "Forwarded claims need valid, unprotected header names", () =>
                {
                    HasError(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = Secret; p.Authentication.Jwt.ForwardClaims["sub"] = "x user"; }), "JWT forwarded claim 'sub' has an invalid header name 'x user'", "space");
                    HasError(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = Secret; p.Authentication.Jwt.ForwardClaims["sub"] = "Transfer-Encoding"; }), "JWT forwarded claim 'sub' targets a protected header", "protected");
                    NoErrors(Endpoint(p => { p.Authentication.Jwt.Enabled = true; p.Authentication.Jwt.SigningKey = Secret; p.Authentication.Jwt.ForwardClaims["sub"] = "x-user-id"; }), "good");
                }),
                C(ValidatorSuite, "IpFilterEntries", "IP filter entries must be addresses or CIDR ranges (checked even when disabled)", () =>
                {
                    foreach (string bad in new[] { "10.0.0.0/33", "not-an-ip", "::1/129", "10.0.0.0/-1", "10.0.0.0/8x", "" })
                        HasError(Endpoint(p => p.IpFilter.Cidrs.Add(bad)), "IP filter entry '" + bad + "' is not a valid address or CIDR range", bad);
                    NoErrors(Endpoint(p => p.IpFilter.Cidrs.AddRange(new[] { "10.0.0.0/8", "192.168.1.1", "::1", "2001:db8::/32", "0.0.0.0/0", "::ffff:10.0.0.1" })), "valid entries");
                }),
                C(ValidatorSuite, "MaintenanceBody", "Maintenance bodies must use known template variables", () =>
                {
                    HasError(Endpoint(p => p.Maintenance.Body = "down {nope}"), "Maintenance body uses unknown template variable '{nope}'", "unknown");
                    NoErrors(Endpoint(p => p.Maintenance.Body = "{\"down\":true,\"id\":\"{request_id}\"}"), "json with request id");
                    NoErrors(Endpoint(p => p.Maintenance.Body = null), "null");
                    NoErrors(Endpoint(p => p.Maintenance.Body = "{\"error\":\"down\",\"nested\":{\"a\":1}}"), "plain JSON without variables");
                    HasError(Endpoint(p => p.Maintenance.Body = "{\"id\":\"{nope}\"}"), "unknown template variable '{nope}'", "unknown variable nested in JSON");
                }),
                C(ValidatorSuite, "RetryStatusCodes", "Retry status codes must be 100-599", () =>
                {
                    HasError(Endpoint(p => p.RetryPolicy.RetryOnStatusCodes.Add(99)), "Retry status code 99 is not a valid HTTP status code", "99");
                    HasError(Endpoint(p => p.RetryPolicy.RetryOnStatusCodes.Add(600)), "Retry status code 600 is not a valid HTTP status code", "600");
                    NoErrors(Endpoint(p => p.RetryPolicy.RetryOnStatusCodes.AddRange(new[] { 100, 429, 599 })), "boundaries");
                }),
                C(ValidatorSuite, "RetryBackoff", "BackoffMaxMs must be at least BackoffBaseMs unless zero", () =>
                {
                    HasError(Endpoint(p => { p.RetryPolicy.BackoffBaseMs = 500; p.RetryPolicy.BackoffMaxMs = 100; }), "Retry BackoffMaxMs must be greater than or equal to BackoffBaseMs", "max < base");
                    NoErrors(Endpoint(p => { p.RetryPolicy.BackoffBaseMs = 500; p.RetryPolicy.BackoffMaxMs = 500; }), "equal");
                    NoErrors(Endpoint(p => { p.RetryPolicy.BackoffBaseMs = 500; p.RetryPolicy.BackoffMaxMs = 0; }), "zero max (no cap)");
                }),
                C(ValidatorSuite, "PinningKeySource", "Pinning rules reject Global and need KeyName for request-reading sources", () =>
                {
                    HasError(Endpoint(p => p.PinningRules.Add(Pin(r => r.KeySource = RequestKeySourceEnum.Global))), "Pinning rule 1 ('r') cannot use key source 'Global'", "global");
                    HasError(Endpoint(p => p.PinningRules.Add(Pin(r => r.KeyName = null))), "Pinning rule 1 ('r') key source Header requires KeyName", "missing name");
                    HasError(Endpoint(p => p.PinningRules.Add(Pin(r => r.KeyName = "bad name"))), "is not a valid header name", "bad header name");
                    NoErrors(Endpoint(p => p.PinningRules.Add(Pin(r => { r.KeySource = RequestKeySourceEnum.AuthIdentity; r.KeyName = null; }))), "auth identity");
                }),
                C(ValidatorSuite, "PinningValues", "Pinning rules need at least one non-empty value", () =>
                {
                    HasError(Endpoint(p => p.PinningRules.Add(Pin(r => r.Values.Clear()))), "needs at least one value", "none");
                    HasError(Endpoint(p => p.PinningRules.Add(Pin(r => r.Values.Add("")))), "contains an empty value", "empty");
                    HasError(Endpoint(p => p.PinningRules.Add(Pin(r => r.Values.Add(null!)))), "contains an empty value", "null");
                }),
                C(ValidatorSuite, "PinningOrigin", "Pinning targets must be bound when the bound list is supplied", () =>
                {
                    HasError(Endpoint(p => p.PinningRules.Add(Pin(r => r.Origin = "o9")), new List<string> { "o1", "o2" }), "targets origin 'o9', which is not bound to this endpoint", "unbound");
                    NoErrors(Endpoint(p => p.PinningRules.Add(Pin(r => r.Origin = "o2")), new List<string> { "o1", "o2" }), "bound");
                    NoErrors(Endpoint(p => p.PinningRules.Add(Pin(r => r.Origin = "o9")), null), "null bound list skips check");
                    HasError(Endpoint(p => p.PinningRules.Add(Pin(r => r.Origin = "O2")), new List<string> { "o2" }), "not bound", "case-sensitive");
                }),
                C(ValidatorSuite, "PinningUnnamedLabel", "Unnamed pinning rules are labelled by index only", () =>
                {
                    List<string> errors = Endpoint(p => { p.PinningRules.Add(Pin(r => { })); p.PinningRules.Add(Pin(r => { r.Name = null; r.Values.Clear(); })); });
                    HasError(errors, "Pinning rule 2 needs at least one value", "label");
                }),
                C(ValidatorSuite, "MultipleErrors", "Every problem is reported, not just the first", () =>
                {
                    List<string> errors = Endpoint(p =>
                    {
                        p.Hosts.Add("bad host");
                        p.IpFilter.Cidrs.Add("nope");
                        p.RetryPolicy.RetryOnStatusCodes.Add(42);
                    });
                    Check.Equal(3, errors.Count, "three errors: " + PolicyTestKit.Join(errors));
                }),
                C(ValidatorSuite, "OriginExpectedStatusCodes", "Health check ExpectedStatusCodes must parse", () =>
                {
                    foreach (string bad in new[] { "abc", "300-200", "99", "600", "200-", "2xx" })
                        HasError(Origin(o => o.HealthCheckRules.ExpectedStatusCodes = bad), "Health check ExpectedStatusCodes is not valid", bad);
                    foreach (string good in new[] { "200", "200-299,301", " 200 , 204 ", "100-599" })
                        NoErrors(Origin(o => o.HealthCheckRules.ExpectedStatusCodes = good), good);
                    NoErrors(Origin(o => o.HealthCheckRules.ExpectedStatusCodes = "  "), "blank means default");
                }),
                C(ValidatorSuite, "OriginHeaders", "Health check header names must be valid tokens", () =>
                {
                    HasError(Origin(o => o.HealthCheckRules.Headers["bad name"] = "v"), "Health check header 'bad name' is not a valid header name", "space");
                    NoErrors(Origin(o => o.HealthCheckRules.Headers["x-probe"] = "anything goes here"), "good");
                }),
                C(ValidatorSuite, "OriginHostHeader", "Health check HostHeader must be non-blank without spaces", () =>
                {
                    HasError(Origin(o => o.HealthCheckRules.HostHeader = "  "), "Health check HostHeader is not valid", "blank");
                    HasError(Origin(o => o.HealthCheckRules.HostHeader = "a b"), "Health check HostHeader is not valid", "space");
                    NoErrors(Origin(o => o.HealthCheckRules.HostHeader = "health.example.com:8080"), "host with port");
                    NoErrors(Origin(o => o.HealthCheckRules.HostHeader = null), "null");
                }),
                C(ValidatorSuite, "GlobalTrustedProxies", "Trusted proxies must be addresses or CIDR ranges", () =>
                {
                    HasError(PolicyValidator.ValidateGlobal(new ForwardingSettings { TrustedProxies = new List<string> { "10.0.0.0/8", "proxy.local" } }, null, null), "Trusted proxy 'proxy.local' is not a valid address or CIDR range", "hostname");
                    NoErrors(PolicyValidator.ValidateGlobal(new ForwardingSettings { TrustedProxies = new List<string> { "10.0.0.0/8", "::1" } }, null, null), "good");
                }),
                C(ValidatorSuite, "GlobalCors", "The global CORS policy is validated", () =>
                {
                    HasError(PolicyValidator.ValidateGlobal(null, new CorsPolicy { AllowCredentials = true, AllowedOrigins = new List<string> { "*" } }, null), "AllowCredentials cannot be combined", "credentials with star");
                    NoErrors(PolicyValidator.ValidateGlobal(null, new CorsPolicy { AllowedOrigins = new List<string> { "https://a.example.com" } }, null), "good");
                }),
                C(ValidatorSuite, "GlobalDuplicateTemplates", "Error templates must not repeat a status code", () =>
                {
                    List<ErrorResponseTemplate> t = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(404, "text/plain", "a"), new ErrorResponseTemplate(404, "text/plain", "b"), null! };
                    HasError(PolicyValidator.ValidateGlobal(null, null, t), "Error response template for status 404 is defined more than once", "duplicate");
                    NoErrors(PolicyValidator.ValidateGlobal(null, null, new List<ErrorResponseTemplate> { new ErrorResponseTemplate(404, "text/plain", "a"), new ErrorResponseTemplate(403, "text/plain", "b") }), "distinct");
                }),
                C(ValidatorSuite, "GlobalTemplateVariables", "Error templates must use known variables (error variables allowed)", () =>
                {
                    HasError(PolicyValidator.ValidateGlobal(null, null, new List<ErrorResponseTemplate> { new ErrorResponseTemplate(500, "text/plain", "{oops}") }), "Error response template for status 500 uses unknown variable '{oops}'", "unknown");
                    NoErrors(PolicyValidator.ValidateGlobal(null, null, new List<ErrorResponseTemplate> { new ErrorResponseTemplate(500, "text/plain", "{STATUS} {Error} {message} {description} {endpoint}") }), "known");
                }),
                C(ValidatorSuite, "IsTokenTable", "IsToken accepts RFC 7230 tchars and rejects separators, controls, and non-ASCII", () =>
                {
                    foreach (string good in new[] { "x-api-key", "X_Custom.1", "!#$%&'*+-.^_`|~", "a", "Authorization", "0" })
                        Check.True(PolicyValidator.IsToken(good), "valid: " + good);
                    foreach (string? bad in new[] { null, "", "a b", "a:b", "a/b", "a\tb", "a(b", "a)b", "a<b", "a>b", "a@b", "a,b", "a;b", "a\\b", "a\"b", "a[b", "a]b", "a?b", "a=b", "{x}", "é", "a\u007f", "a\r\n" })
                        Check.False(PolicyValidator.IsToken(bad), "invalid: " + (bad ?? "null"));
                })
            };

            return new TestSuiteDescriptor(suiteId: ValidatorSuite, displayName: "v6 Policy Validator (unit)", cases: cases);
        }

        private static List<string> Endpoint(Action<EndpointPolicySet> mutate, IEnumerable<string>? bound = null)
        {
            EndpointPolicySet set = new EndpointPolicySet();
            mutate(set);
            return PolicyValidator.ValidateEndpoint(set, bound);
        }

        private static List<string> Origin(Action<OriginPolicySet> mutate)
        {
            OriginPolicySet set = new OriginPolicySet();
            mutate(set);
            return PolicyValidator.ValidateOrigin(set);
        }

        private static void ApiKeys(EndpointPolicySet p, params StaticApiKey[] keys)
        {
            p.Authentication.ApiKey.Enabled = true;
            p.Authentication.ApiKey.Keys.AddRange(keys);
        }

        private static PinningRule Pin(Action<PinningRule> mutate)
        {
            PinningRule r = new PinningRule { Name = "r", KeySource = RequestKeySourceEnum.Header, KeyName = "x-tenant", Values = new List<string> { "acme" }, Origin = "o1" };
            mutate(r);
            return r;
        }

        private static void NoErrors(List<string> errors, string label)
        {
            Check.True(errors.Count == 0, label + ": expected no errors but got: " + PolicyTestKit.Join(errors));
        }

        private static void HasError(List<string> errors, string fragment, string label)
        {
            Check.True(errors.Any(e => e.Contains(fragment, StringComparison.Ordinal)), label + ": expected an error containing [" + fragment + "] but got: " + PolicyTestKit.Join(errors));
        }

        #endregion

        #region Serialization

        /// <summary>
        /// Policy JSON round-trip, cloning, and signature suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor SerializationSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(SerializationSuite, "EndpointRoundTrip", "Every endpoint policy field survives ToJson and ApplyJson", () =>
                {
                    EndpointPolicySet src = new EndpointPolicySet();
                    PopulateEndpoint(src);
                    string json = EndpointPolicySet.ToJson(src);
                    ApiEndpointConfig target = new ApiEndpointConfig("e1");
                    EndpointPolicySet.ApplyJson(json, target);
                    AssertEndpoint(target, "config");
                    Check.Equal(json, EndpointPolicySet.ToJson(target), "re-serialized JSON identical");
                    ApiEndpoint live = new ApiEndpoint();
                    EndpointPolicySet.ApplyJson(json, live);
                    AssertEndpoint(live, "live");
                }),
                C(SerializationSuite, "OriginRoundTrip", "Every origin policy field survives ToJson and ApplyJson", () =>
                {
                    OriginPolicySet src = new OriginPolicySet();
                    PopulateOrigin(src);
                    string json = OriginPolicySet.ToJson(src);
                    OriginServerConfig cfg = new OriginServerConfig("o1");
                    OriginPolicySet.ApplyJson(json, cfg);
                    AssertOrigin(cfg, "config");
                    OriginServer live = new OriginServer();
                    OriginPolicySet.ApplyJson(json, live);
                    AssertOrigin(live, "live");
                    Check.Equal(json, OriginPolicySet.ToJson(live), "re-serialized JSON identical");
                }),
                C(SerializationSuite, "EnumsAsStrings", "Enums serialize as their names", () =>
                {
                    EndpointPolicySet src = new EndpointPolicySet();
                    PopulateEndpoint(src);
                    string json = EndpointPolicySet.ToJson(src);
                    foreach (string fragment in new[]
                    {
                        "\"Source\":\"Header\"", "\"Source\":\"Cookie\"", "\"Source\":\"Query\"", "\"Operator\":\"In\"", "\"Operator\":\"Regex\"",
                        "\"Phase\":\"Response\"", "\"Action\":\"Remove\"", "\"KeySource\":\"Header\"", "\"KeySource\":\"Cookie\"",
                        "\"Mode\":\"Deny\"", "\"Fallback\":\"Reject\""
                    })
                        Check.Contains(json, fragment, "fragment " + fragment);
                    Check.False(json.Contains("\"Mode\":1"), "no numeric enums");
                }),
                C(SerializationSuite, "NullsOmitted", "Null values (including an inherited Cors) are omitted from JSON", () =>
                {
                    string json = EndpointPolicySet.ToJson(new EndpointPolicySet());
                    Check.False(json.Contains("\"Cors\""), "Cors omitted");
                    Check.False(json.Contains("\"KeyName\":null"), "null KeyName omitted");
                    Check.False(json.Contains(":null"), "no null literals");
                }),
                C(SerializationSuite, "EnumNumbersAccepted", "Deserialize accepts numeric enum values and case-insensitive names/properties", () =>
                {
                    EndpointPolicySet? s = PolicyCloner.Deserialize<EndpointPolicySet>("{\"ipfilter\":{\"mode\":1},\"ratelimit\":{\"keysource\":\"header\",\"KEYNAME\":\"x\"}}");
                    Check.True(s != null, "parsed");
                    Check.Equal(IpFilterModeEnum.Deny, s!.IpFilter.Mode, "numeric enum");
                    Check.Equal(RequestKeySourceEnum.Header, s.RateLimit.KeySource, "lowercase enum name");
                    Check.Equal("x", s.RateLimit.KeyName, "case-insensitive property");
                }),
                C(SerializationSuite, "DeserializeGarbage", "Deserialize returns null for garbage, empty, or wrong-shaped input", () =>
                {
                    foreach (string? bad in new[] { null, "", "   ", "not json", "{", "[1,2]", "\"text\"", "{\"RateLimit\":\"oops\"}", "{\"IpFilter\":{\"Mode\":\"Sideways\"}}" })
                        Check.True(PolicyCloner.Deserialize<EndpointPolicySet>(bad) == null, "null for " + (bad ?? "null"));
                    Check.True(PolicyCloner.Deserialize<List<string>>("{}") == null, "wrong shape list");
                }),
                C(SerializationSuite, "DeserializeInvalidNested", "A nested value rejected by a setter yields null instead of throwing", () =>
                {
                    Check.True(PolicyCloner.Deserialize<EndpointPolicySet>("{\"HeaderRules\":[{\"Name\":\"  \"}]}") == null, "blank header rule name");
                    Check.True(PolicyCloner.Deserialize<EndpointPolicySet>("{\"PinningRules\":[{\"Origin\":\"\"}]}") == null, "blank pinning origin");
                }),
                C(SerializationSuite, "DeserializeClamps", "Deserialized values pass through clamping setters", () =>
                {
                    EndpointPolicySet? s = PolicyCloner.Deserialize<EndpointPolicySet>("{\"RateLimit\":{\"PermitLimit\":0,\"WindowSeconds\":999999},\"Maintenance\":{\"StatusCode\":100},\"Hosts\":null}");
                    Check.True(s != null, "parsed");
                    Check.Equal(1, s!.RateLimit.PermitLimit, "permit clamped");
                    Check.Equal(86400, s.RateLimit.WindowSeconds, "window clamped");
                    Check.Equal(200, s.Maintenance.StatusCode, "status clamped");
                    Check.True(s.Hosts != null && s.Hosts.Count == 0, "null list coalesced");
                }),
                C(SerializationSuite, "SerializeNull", "Serialize(null) returns null and Clone(null) returns null", () =>
                {
                    Check.True(PolicyCloner.Serialize(null) == null, "serialize");
                    Check.True(PolicyCloner.Clone<RateLimitPolicy>(null) == null, "clone");
                }),
                C(SerializationSuite, "JsonOptions", "JsonOptions are compact, case-insensitive, omit nulls, and use string enums", () =>
                {
                    JsonSerializerOptions o = PolicyCloner.JsonOptions;
                    Check.False(o.WriteIndented, "compact");
                    Check.True(o.PropertyNameCaseInsensitive, "case-insensitive");
                    Check.Equal(System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull, o.DefaultIgnoreCondition, "ignore nulls");
                    Check.True(o.Converters.Any(c => c is System.Text.Json.Serialization.JsonStringEnumConverter), "string enum converter");
                }),
                C(SerializationSuite, "CloneIndependent", "Clone produces a deep, independent copy", () =>
                {
                    EndpointPolicySet src = new EndpointPolicySet();
                    PopulateEndpoint(src);
                    EndpointAuthenticationPolicy clone = PolicyCloner.Clone(src.Authentication)!;
                    Check.False(ReferenceEquals(clone, src.Authentication), "new instance");
                    clone.ApiKey.Keys[0].Key = "changed-key-000000000";
                    clone.Jwt.RequiredClaims["extra"] = "*";
                    clone.Jwt.ValidIssuers.Clear();
                    Check.Equal(LongKey, src.Authentication.ApiKey.Keys[0].Key, "nested key unchanged");
                    Check.False(src.Authentication.Jwt.RequiredClaims.ContainsKey("extra"), "nested dictionary unchanged");
                    Check.Equal(1, src.Authentication.Jwt.ValidIssuers.Count, "nested list unchanged");
                    List<PinningRule> rules = PolicyCloner.Clone(src.PinningRules)!;
                    rules[0].Values.Add("x");
                    Check.Equal(2, src.PinningRules[0].Values.Count, "list of objects deep-cloned");
                }),
                C(SerializationSuite, "CopyEndpointPolicies", "CopyEndpointPolicies deep-copies every field", () =>
                {
                    EndpointPolicySet src = new EndpointPolicySet();
                    PopulateEndpoint(src);
                    ApiEndpointConfig dst = new ApiEndpointConfig("e1");
                    PolicyCloner.CopyEndpointPolicies(src, dst);
                    AssertEndpoint(dst, "copied");
                    dst.Hosts.Add("other.example.com");
                    dst.RateLimit.PermitLimit = 1;
                    dst.Cors!.AllowedOrigins.Clear();
                    dst.HeaderRules[0].Value = "changed";
                    AssertEndpoint(src, "source untouched");
                }),
                C(SerializationSuite, "CopyEndpointCorsNull", "CopyEndpointPolicies copies a null Cors as null (inherit)", () =>
                {
                    EndpointPolicySet src = new EndpointPolicySet();
                    ApiEndpointConfig dst = new ApiEndpointConfig("e1");
                    PopulateEndpoint(dst);
                    PolicyCloner.CopyEndpointPolicies(src, dst);
                    Check.True(dst.Cors == null, "cors reset to inherit");
                    AssertEndpointDefaults(dst, "dst");
                }),
                C(SerializationSuite, "CopyNullThrows", "Copy methods reject null arguments", () =>
                {
                    Check.Throws<ArgumentNullException>(() => PolicyCloner.CopyEndpointPolicies(null!, new EndpointPolicySet()), "endpoint from");
                    Check.Throws<ArgumentNullException>(() => PolicyCloner.CopyEndpointPolicies(new EndpointPolicySet(), null!), "endpoint to");
                    Check.Throws<ArgumentNullException>(() => PolicyCloner.CopyOriginPolicies(null!, new OriginPolicySet()), "origin from");
                    Check.Throws<ArgumentNullException>(() => PolicyCloner.CopyOriginPolicies(new OriginPolicySet(), null!), "origin to");
                    Check.Throws<ArgumentNullException>(() => PolicyCloner.EndpointSignature(null!), "endpoint signature");
                    Check.Throws<ArgumentNullException>(() => PolicyCloner.OriginSignature(null!), "origin signature");
                }),
                C(SerializationSuite, "CopyOriginPolicies", "CopyOriginPolicies deep-copies every field", () =>
                {
                    OriginPolicySet src = new OriginPolicySet();
                    PopulateOrigin(src);
                    OriginServer dst = new OriginServer();
                    PolicyCloner.CopyOriginPolicies(src, dst);
                    AssertOrigin(dst, "copied");
                    dst.HealthCheckRules.Headers["x-other"] = "2";
                    dst.Connection.MaxConnections = 1;
                    AssertOrigin(src, "source untouched");
                }),
                C(SerializationSuite, "FromCopies", "EndpointPolicySet.From copies from any IEndpointPolicies", () =>
                {
                    ApiEndpoint live = new ApiEndpoint();
                    PopulateEndpoint(live);
                    EndpointPolicySet set = EndpointPolicySet.From(live);
                    AssertEndpoint(set, "from");
                    set.Hosts.Clear();
                    Check.Equal(2, live.Hosts.Count, "independent");
                }),
                C(SerializationSuite, "ApplyJsonNullResets", "ApplyJson with null, empty, or garbage resets the target to defaults", () =>
                {
                    foreach (string? json in new[] { null, "", "garbage", "[]" })
                    {
                        ApiEndpointConfig e = new ApiEndpointConfig("e1");
                        PopulateEndpoint(e);
                        EndpointPolicySet.ApplyJson(json, e);
                        AssertEndpointDefaults(e, "endpoint " + (json ?? "null"));
                        OriginServerConfig o = new OriginServerConfig("o1");
                        PopulateOrigin(o);
                        OriginPolicySet.ApplyJson(json, o);
                        AssertOriginDefaults(o, "origin " + (json ?? "null"));
                    }
                }),
                C(SerializationSuite, "ApplyJsonPartial", "ApplyJson with partial JSON fills omitted fields with defaults", () =>
                {
                    ApiEndpointConfig e = new ApiEndpointConfig("e1");
                    EndpointPolicySet.ApplyJson("{\"RateLimit\":{\"Enabled\":true,\"PermitLimit\":7}}", e);
                    Check.True(e.RateLimit.Enabled, "enabled");
                    Check.Equal(7, e.RateLimit.PermitLimit, "permit");
                    Check.Equal(60, e.RateLimit.WindowSeconds, "window default");
                    Check.True(e.Cors == null && e.Hosts.Count == 0 && !e.Maintenance.Enabled, "others default");
                    OriginServerConfig o = new OriginServerConfig("o1");
                    OriginPolicySet.ApplyJson("{\"Connection\":{\"MaxConnections\":5}}", o);
                    Check.Equal(5, o.Connection.MaxConnections, "max connections");
                    Check.Equal(300, o.Connection.DnsRefreshSeconds, "dns default");
                    Check.Equal(1000, o.HealthCheckRules.TimeoutMs, "health default");
                }),
                C(SerializationSuite, "ToJsonDefaultsEmptyObjectNotNull", "ToJson of defaults is a JSON object", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(EndpointPolicySet.ToJson(new EndpointPolicySet())))
                        Check.Equal(JsonValueKind.Object, doc.RootElement.ValueKind, "object");
                    using (JsonDocument doc = JsonDocument.Parse(OriginPolicySet.ToJson(new OriginPolicySet())))
                        Check.True(doc.RootElement.TryGetProperty("HealthCheckRules", out _) && doc.RootElement.TryGetProperty("Connection", out _), "origin properties");
                }),
                C(SerializationSuite, "SignatureStable", "Equal policies produce equal signatures", () =>
                {
                    EndpointPolicySet a = new EndpointPolicySet();
                    EndpointPolicySet b = new EndpointPolicySet();
                    PopulateEndpoint(a);
                    PopulateEndpoint(b);
                    Check.Equal(PolicyCloner.EndpointSignature(a), PolicyCloner.EndpointSignature(b), "endpoint");
                    OriginPolicySet oa = new OriginPolicySet();
                    OriginPolicySet ob = new OriginPolicySet();
                    PopulateOrigin(oa);
                    PopulateOrigin(ob);
                    Check.Equal(PolicyCloner.OriginSignature(oa), PolicyCloner.OriginSignature(ob), "origin");
                    Check.Equal(PolicyCloner.EndpointSignature(new ApiEndpoint()), PolicyCloner.EndpointSignature(new ApiEndpointConfig("x")), "live and config defaults agree");
                }),
                C(SerializationSuite, "SignatureCorsInherit", "An inherited (null) Cors and an explicit default Cors have different signatures", () =>
                {
                    EndpointPolicySet a = new EndpointPolicySet();
                    EndpointPolicySet b = new EndpointPolicySet { Cors = new CorsPolicy() };
                    Check.Contains(PolicyCloner.EndpointSignature(a), "inherit", "inherit marker");
                    Check.False(PolicyCloner.EndpointSignature(a) == PolicyCloner.EndpointSignature(b), "differs");
                })
            };

            List<KeyValuePair<string, Action<EndpointPolicySet>>> endpointMutations = new List<KeyValuePair<string, Action<EndpointPolicySet>>>
            {
                M("Hosts", p => p.Hosts.Add("a.example.com")),
                M("MatchConditions", p => p.MatchConditions.Add(new MatchCondition())),
                M("MatchConditionIgnoreCase", p => p.MatchConditions[0].IgnoreCase = !p.MatchConditions[0].IgnoreCase),
                M("HeaderRules", p => p.HeaderRules.Add(new HeaderRule())),
                M("HeaderRuleValue", p => p.HeaderRules[0].Value = "other"),
                M("RateLimitEnabled", p => p.RateLimit.Enabled = !p.RateLimit.Enabled),
                M("RateLimitKeyName", p => p.RateLimit.KeyName = "x-other"),
                M("CorsMaxAge", p => p.Cors!.MaxAgeSeconds = 1),
                M("CorsRemoved", p => p.Cors = null),
                M("AffinityKeyName", p => p.Affinity.KeyName = "other"),
                M("AffinityCookieSameSite", p => p.Affinity.Cookie.SameSite = "None"),
                M("AuthInvokeCallback", p => p.Authentication.InvokeCallback = false),
                M("AuthApiKeyHeader", p => p.Authentication.ApiKey.HeaderName = "x-other"),
                M("AuthStaticKeyActive", p => p.Authentication.ApiKey.Keys[0].Active = true),
                M("AuthJwtRequiredClaim", p => p.Authentication.Jwt.RequiredClaims["tenant"] = "*"),
                M("AuthJwtSkew", p => p.Authentication.Jwt.ClockSkewSeconds = 6),
                M("IpFilterMode", p => p.IpFilter.Mode = IpFilterModeEnum.Allow),
                M("IpFilterCidr", p => p.IpFilter.Cidrs.Add("192.168.0.0/16")),
                M("MaintenanceBody", p => p.Maintenance.Body = "other"),
                M("RetryCodes", p => p.RetryPolicy.RetryOnStatusCodes.Add(504)),
                M("RetryJitter", p => p.RetryPolicy.Jitter = true),
                M("TimeoutIdle", p => p.Timeouts.IdleTimeoutMs = 1),
                M("CompressionLevel", p => p.Compression.Level = CompressionLevelEnum.Fastest),
                M("CompressionTypes", p => p.Compression.ContentTypes.Add("image/svg+xml")),
                M("PinningFallback", p => p.PinningRules[0].Fallback = PinningFallbackEnum.Pool),
                M("PinningValues", p => p.PinningRules[0].Values.Add("initech")),
                M("PinningRemoved", p => p.PinningRules.Clear())
            };
            foreach (KeyValuePair<string, Action<EndpointPolicySet>> m in endpointMutations)
            {
                KeyValuePair<string, Action<EndpointPolicySet>> mutation = m;
                cases.Add(C(SerializationSuite, "EndpointSignature" + mutation.Key, "Endpoint signature changes when " + mutation.Key + " changes", () =>
                {
                    EndpointPolicySet set = new EndpointPolicySet();
                    PopulateEndpoint(set);
                    string before = PolicyCloner.EndpointSignature(set);
                    mutation.Value(set);
                    Check.False(before == PolicyCloner.EndpointSignature(set), "signature changed");
                }));
            }

            List<KeyValuePair<string, Action<OriginPolicySet>>> originMutations = new List<KeyValuePair<string, Action<OriginPolicySet>>>
            {
                new KeyValuePair<string, Action<OriginPolicySet>>("ExpectedStatusCodes", o => o.HealthCheckRules.ExpectedStatusCodes = "200"),
                new KeyValuePair<string, Action<OriginPolicySet>>("BodyContains", o => o.HealthCheckRules.BodyContains = "healthy"),
                new KeyValuePair<string, Action<OriginPolicySet>>("Headers", o => o.HealthCheckRules.Headers["x-new"] = "1"),
                new KeyValuePair<string, Action<OriginPolicySet>>("HostHeader", o => o.HealthCheckRules.HostHeader = "other.example.com"),
                new KeyValuePair<string, Action<OriginPolicySet>>("Port", o => o.HealthCheckRules.Port = 9000),
                new KeyValuePair<string, Action<OriginPolicySet>>("TimeoutMs", o => o.HealthCheckRules.TimeoutMs = 999),
                new KeyValuePair<string, Action<OriginPolicySet>>("DnsRefresh", o => o.Connection.DnsRefreshSeconds = 61),
                new KeyValuePair<string, Action<OriginPolicySet>>("IdleConnection", o => o.Connection.IdleConnectionSeconds = 31),
                new KeyValuePair<string, Action<OriginPolicySet>>("MaxConnections", o => o.Connection.MaxConnections = 65)
            };
            foreach (KeyValuePair<string, Action<OriginPolicySet>> m in originMutations)
            {
                KeyValuePair<string, Action<OriginPolicySet>> mutation = m;
                cases.Add(C(SerializationSuite, "OriginSignature" + mutation.Key, "Origin signature changes when " + mutation.Key + " changes", () =>
                {
                    OriginPolicySet set = new OriginPolicySet();
                    PopulateOrigin(set);
                    string before = PolicyCloner.OriginSignature(set);
                    mutation.Value(set);
                    Check.False(before == PolicyCloner.OriginSignature(set), "signature changed");
                }));
            }

            return new TestSuiteDescriptor(suiteId: SerializationSuite, displayName: "v6 Policy Serialization and Signatures (unit)", cases: cases);
        }

        private static KeyValuePair<string, Action<EndpointPolicySet>> M(string name, Action<EndpointPolicySet> action)
        {
            return new KeyValuePair<string, Action<EndpointPolicySet>>(name, action);
        }

        #endregion

        #region Models

        /// <summary>
        /// Policy model defaults and clamping suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ModelsSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(ModelsSuite, "HeaderRule", "HeaderRule defaults, constructor, and name validation", () =>
                {
                    HeaderRule r = new HeaderRule();
                    Check.True(r.Phase == HeaderRulePhaseEnum.Request && r.Action == HeaderRuleActionEnum.Set && r.Name == "x-switchboard" && r.Value == null, "defaults");
                    HeaderRule c = new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Add, "  x-a  ", "v");
                    Check.True(c.Phase == HeaderRulePhaseEnum.Response && c.Action == HeaderRuleActionEnum.Add && c.Name == "x-a" && c.Value == "v", "constructor trims name");
                    Check.Throws<ArgumentNullException>(() => r.Name = " ", "blank name");
                    Check.Throws<ArgumentNullException>(() => r.Name = null!, "null name");
                }),
                C(ModelsSuite, "RateLimitDefaults", "RateLimitPolicy defaults", () =>
                {
                    RateLimitPolicy r = new RateLimitPolicy();
                    Check.True(!r.Enabled && r.PermitLimit == 100 && r.WindowSeconds == 60 && r.Burst == 0 && r.KeySource == RequestKeySourceEnum.ClientIp && r.KeyName == null && r.IncludeHeaders, "defaults");
                    Check.Equal(100, r.EffectiveBurst, "effective burst defaults to permit limit");
                    r.Burst = 250;
                    Check.Equal(250, r.EffectiveBurst, "explicit burst");
                }),
                C(ModelsSuite, "RateLimitClamping", "RateLimitPolicy clamps PermitLimit, WindowSeconds, and Burst", () =>
                {
                    RateLimitPolicy r = new RateLimitPolicy { PermitLimit = 0, WindowSeconds = 0, Burst = -5 };
                    Check.True(r.PermitLimit == 1 && r.WindowSeconds == 1 && r.Burst == 0, "lower bounds");
                    r.PermitLimit = 2000000; r.WindowSeconds = 100000; r.Burst = 2000000;
                    Check.True(r.PermitLimit == 1000000 && r.WindowSeconds == 86400 && r.Burst == 1000000, "upper bounds");
                    r.PermitLimit = 1000000; r.WindowSeconds = 86400;
                    Check.True(r.PermitLimit == 1000000 && r.WindowSeconds == 86400, "exact maxima kept");
                }),
                C(ModelsSuite, "Cors", "CorsPolicy defaults, null coalescing, and MaxAge clamping", () =>
                {
                    CorsPolicy c = new CorsPolicy();
                    Check.False(c.Enabled, "disabled");
                    Check.Equal(0, c.AllowedOrigins.Count, "no origins");
                    Check.Equal("GET,HEAD,POST,PUT,PATCH,DELETE,OPTIONS", String.Join(",", c.AllowedMethods), "methods");
                    Check.Equal("*", String.Join(",", c.AllowedHeaders), "headers");
                    Check.Equal(0, c.ExposedHeaders.Count, "exposed");
                    Check.False(c.AllowCredentials, "credentials");
                    Check.Equal(600, c.MaxAgeSeconds, "max age");
                    c.MaxAgeSeconds = -1; Check.Equal(0, c.MaxAgeSeconds, "min");
                    c.MaxAgeSeconds = 100000; Check.Equal(86400, c.MaxAgeSeconds, "max");
                    c.AllowedOrigins = null!; c.AllowedMethods = null!; c.AllowedHeaders = null!; c.ExposedHeaders = null!;
                    Check.True(c.AllowedOrigins.Count == 0 && c.AllowedMethods.Count == 0 && c.AllowedHeaders.Count == 0 && c.ExposedHeaders.Count == 0, "null coalesced to empty");
                }),
                C(ModelsSuite, "Affinity", "AffinityPolicy defaults and null coalescing", () =>
                {
                    AffinityPolicy a = new AffinityPolicy();
                    Check.True(a.KeySource == null && a.KeyName == null && a.Cookie != null, "defaults");
                    a.Cookie = null!;
                    Check.True(a.Cookie != null && !a.Cookie.Enabled, "null cookie coalesced");
                }),
                C(ModelsSuite, "AffinityCookie", "AffinityCookieSettings defaults, clamping, and normalization", () =>
                {
                    AffinityCookieSettings c = new AffinityCookieSettings();
                    Check.True(!c.Enabled && c.Name == "sb-affinity" && c.TtlSeconds == 0 && c.Path == "/" && !c.Secure && c.HttpOnly && c.SameSite == "Lax", "defaults");
                    c.TtlSeconds = -1; Check.Equal(0, c.TtlSeconds, "ttl min");
                    c.TtlSeconds = 40000000; Check.Equal(31536000, c.TtlSeconds, "ttl max");
                    c.Path = " "; Check.Equal("/", c.Path, "blank path");
                    c.Path = " /api "; Check.Equal("/api", c.Path, "trimmed path");
                    c.Name = "  aff  "; Check.Equal("aff", c.Name, "trimmed name");
                    Check.Throws<ArgumentNullException>(() => c.Name = "", "blank name");
                    c.SameSite = "strict"; Check.Equal("Strict", c.SameSite, "strict");
                    c.SameSite = " NONE "; Check.Equal("None", c.SameSite, "none");
                    c.SameSite = "bogus"; Check.Equal("Lax", c.SameSite, "unknown -> Lax");
                    c.SameSite = null!; Check.Equal("Lax", c.SameSite, "null -> Lax");
                }),
                C(ModelsSuite, "StaticApiKey", "StaticApiKey defaults and name normalization", () =>
                {
                    StaticApiKey k = new StaticApiKey();
                    Check.True(k.Name == "api-key" && k.Key == null && k.KeySha256 == null && k.Active, "defaults");
                    k.Name = "  "; Check.Equal("api-key", k.Name, "blank name");
                    StaticApiKey c = new StaticApiKey(" svc ", "secret");
                    Check.True(c.Name == "svc" && c.Key == "secret" && c.Active, "constructor");
                }),
                C(ModelsSuite, "ApiKeySettings", "ApiKeyAuthSettings defaults and normalization", () =>
                {
                    ApiKeyAuthSettings s = new ApiKeyAuthSettings();
                    Check.True(!s.Enabled && s.HeaderName == "x-api-key" && s.QueryParameter == null && s.Keys.Count == 0 && s.UseCredentialStore && s.StripFromRequest, "defaults");
                    s.HeaderName = " "; Check.Equal("x-api-key", s.HeaderName, "blank header");
                    s.HeaderName = " X-Key "; Check.Equal("X-Key", s.HeaderName, "trimmed header");
                    s.Keys = null!; Check.True(s.Keys != null && s.Keys.Count == 0, "null keys");
                }),
                C(ModelsSuite, "JwtSettingsDefaults", "JwtAuthSettings defaults and null coalescing", () =>
                {
                    JwtAuthSettings j = new JwtAuthSettings();
                    Check.True(!j.Enabled && j.JwksUrl == null && j.SigningKey == null, "scalars");
                    Check.True(j.ValidIssuers.Count == 0 && j.ValidAudiences.Count == 0 && j.RequiredClaims.Count == 0 && j.ForwardClaims.Count == 0 && j.AllowedAlgorithms.Count == 0, "collections empty");
                    Check.True(j.ClockSkewSeconds == 60 && j.IdentityClaim == "sub" && j.JwksRefreshSeconds == 3600, "numbers");
                    j.ValidIssuers = null!; j.ValidAudiences = null!; j.RequiredClaims = null!; j.ForwardClaims = null!; j.AllowedAlgorithms = null!;
                    Check.True(j.ValidIssuers != null && j.ValidAudiences != null && j.RequiredClaims != null && j.ForwardClaims != null && j.AllowedAlgorithms != null, "null coalesced");
                    j.IdentityClaim = ""; Check.Equal("sub", j.IdentityClaim, "blank identity claim");
                    j.IdentityClaim = " email "; Check.Equal("email", j.IdentityClaim, "trimmed identity claim");
                }),
                C(ModelsSuite, "JwtSettingsClamping", "JwtAuthSettings clamps ClockSkewSeconds and JwksRefreshSeconds", () =>
                {
                    JwtAuthSettings j = new JwtAuthSettings { ClockSkewSeconds = -1, JwksRefreshSeconds = 1 };
                    Check.True(j.ClockSkewSeconds == 0 && j.JwksRefreshSeconds == 30, "lower");
                    j.ClockSkewSeconds = 99999; j.JwksRefreshSeconds = 999999;
                    Check.True(j.ClockSkewSeconds == 3600 && j.JwksRefreshSeconds == 86400, "upper");
                }),
                C(ModelsSuite, "EndpointAuthentication", "EndpointAuthenticationPolicy defaults and AnyBuiltInEnabled", () =>
                {
                    EndpointAuthenticationPolicy p = new EndpointAuthenticationPolicy();
                    Check.True(!p.ApiKey.Enabled && !p.Jwt.Enabled && !p.InvokeCallback && !p.AnyBuiltInEnabled, "defaults");
                    p.ApiKey.Enabled = true; Check.True(p.AnyBuiltInEnabled, "api key");
                    p.ApiKey.Enabled = false; p.Jwt.Enabled = true; Check.True(p.AnyBuiltInEnabled, "jwt");
                    p.ApiKey.Enabled = true; Check.True(p.AnyBuiltInEnabled, "both");
                    p.ApiKey = null!; p.Jwt = null!;
                    Check.True(p.ApiKey != null && p.Jwt != null && !p.AnyBuiltInEnabled, "null coalesced to disabled defaults");
                    p.InvokeCallback = true; Check.False(p.AnyBuiltInEnabled, "callback alone is not built-in");
                }),
                C(ModelsSuite, "IpFilter", "IpFilterPolicy defaults and null coalescing", () =>
                {
                    IpFilterPolicy f = new IpFilterPolicy();
                    Check.True(!f.Enabled && f.Mode == IpFilterModeEnum.Allow && f.Cidrs.Count == 0, "defaults");
                    f.Cidrs = null!; Check.True(f.Cidrs != null, "null coalesced");
                }),
                C(ModelsSuite, "MatchCondition", "MatchCondition defaults, constructor, and name validation", () =>
                {
                    MatchCondition m = new MatchCondition();
                    Check.True(m.Source == MatchConditionSourceEnum.Header && m.Name == "x-switchboard" && m.Operator == MatchConditionOperatorEnum.Equals && m.Value == null && !m.IgnoreCase, "defaults");
                    MatchCondition c = new MatchCondition(MatchConditionSourceEnum.Query, " v ", MatchConditionOperatorEnum.Prefix, "2");
                    Check.True(c.Source == MatchConditionSourceEnum.Query && c.Name == "v" && c.Operator == MatchConditionOperatorEnum.Prefix && c.Value == "2", "constructor");
                    Check.Throws<ArgumentNullException>(() => m.Name = "", "blank");
                }),
                C(ModelsSuite, "Maintenance", "MaintenancePolicy defaults and clamping", () =>
                {
                    MaintenancePolicy m = new MaintenancePolicy();
                    Check.True(!m.Enabled && m.StatusCode == 503 && m.ContentType == "application/json" && m.Body == null && m.RetryAfterSeconds == 0, "defaults");
                    m.StatusCode = 199; Check.Equal(200, m.StatusCode, "status min");
                    m.StatusCode = 600; Check.Equal(599, m.StatusCode, "status max");
                    m.RetryAfterSeconds = -1; Check.Equal(0, m.RetryAfterSeconds, "retry-after min");
                    m.RetryAfterSeconds = 90000; Check.Equal(86400, m.RetryAfterSeconds, "retry-after max");
                    m.ContentType = " "; Check.Equal("application/json", m.ContentType, "blank content type");
                    m.ContentType = " text/html "; Check.Equal("text/html", m.ContentType, "trimmed content type");
                }),
                C(ModelsSuite, "RetryDefaults", "RetryPolicy defaults", () =>
                {
                    RetryPolicy r = new RetryPolicy();
                    Check.True(r.RetryOnStatusCodes.Count == 0 && r.BackoffBaseMs == 0 && r.BackoffMaxMs == 2000 && r.Jitter && r.BudgetPercent == 0 && r.BudgetMinRetries == 3 && r.BudgetWindowSeconds == 10 && r.RespectRetryAfter && r.MaxRetryAfterMs == 2000, "defaults");
                    r.RetryOnStatusCodes = null!; Check.True(r.RetryOnStatusCodes != null, "null coalesced");
                }),
                C(ModelsSuite, "RetryClamping", "RetryPolicy clamps every numeric field", () =>
                {
                    RetryPolicy r = new RetryPolicy { BackoffBaseMs = -1, BackoffMaxMs = -1, BudgetPercent = -1, BudgetMinRetries = -1, BudgetWindowSeconds = 0, MaxRetryAfterMs = -1 };
                    Check.True(r.BackoffBaseMs == 0 && r.BackoffMaxMs == 0 && r.BudgetPercent == 0 && r.BudgetMinRetries == 0 && r.BudgetWindowSeconds == 1 && r.MaxRetryAfterMs == 0, "lower");
                    r.BackoffBaseMs = 70000; r.BackoffMaxMs = 70000; r.BudgetPercent = 101; r.BudgetMinRetries = 10001; r.BudgetWindowSeconds = 3601; r.MaxRetryAfterMs = 60001;
                    Check.True(r.BackoffBaseMs == 60000 && r.BackoffMaxMs == 60000 && r.BudgetPercent == 100 && r.BudgetMinRetries == 10000 && r.BudgetWindowSeconds == 3600 && r.MaxRetryAfterMs == 60000, "upper");
                }),
                C(ModelsSuite, "Timeouts", "TimeoutPolicy defaults and clamping", () =>
                {
                    TimeoutPolicy t = new TimeoutPolicy();
                    Check.True(t.ConnectTimeoutMs == 0 && t.ResponseHeadersTimeoutMs == 0 && t.IdleTimeoutMs == 0, "defaults");
                    t.ConnectTimeoutMs = -1; t.ResponseHeadersTimeoutMs = -1; t.IdleTimeoutMs = -1;
                    Check.True(t.ConnectTimeoutMs == 0 && t.ResponseHeadersTimeoutMs == 0 && t.IdleTimeoutMs == 0, "lower");
                    t.ConnectTimeoutMs = 700000; t.ResponseHeadersTimeoutMs = 4000000; t.IdleTimeoutMs = 4000000;
                    Check.True(t.ConnectTimeoutMs == 600000 && t.ResponseHeadersTimeoutMs == 3600000 && t.IdleTimeoutMs == 3600000, "upper");
                }),
                C(ModelsSuite, "PinningRule", "PinningRule defaults and validation", () =>
                {
                    PinningRule p = new PinningRule();
                    Check.True(p.Enabled && p.Name == null && p.KeySource == RequestKeySourceEnum.Header && p.KeyName == null && p.Values.Count == 0 && p.Origin == "origin" && p.Fallback == PinningFallbackEnum.Pool, "defaults");
                    p.Values = null!; Check.True(p.Values != null, "null values coalesced");
                    p.Origin = " o1 "; Check.Equal("o1", p.Origin, "trimmed origin");
                    Check.Throws<ArgumentNullException>(() => p.Origin = " ", "blank origin");
                }),
                C(ModelsSuite, "ErrorResponseTemplate", "ErrorResponseTemplate defaults, clamping, and normalization", () =>
                {
                    ErrorResponseTemplate t = new ErrorResponseTemplate();
                    Check.True(t.StatusCode == 500 && t.ContentType == "application/json" && t.Body == "", "defaults");
                    t.StatusCode = 399; Check.Equal(400, t.StatusCode, "min");
                    t.StatusCode = 600; Check.Equal(599, t.StatusCode, "max");
                    t.ContentType = ""; Check.Equal("application/json", t.ContentType, "blank content type");
                    t.Body = null!; Check.Equal("", t.Body, "null body");
                    ErrorResponseTemplate c = new ErrorResponseTemplate(200, " text/plain ", "x");
                    Check.True(c.StatusCode == 400 && c.ContentType == "text/plain" && c.Body == "x", "constructor clamps and trims");
                }),
                C(ModelsSuite, "Forwarding", "ForwardingSettings defaults", () =>
                {
                    ForwardingSettings f = new ForwardingSettings();
                    Check.True(f.TrustedProxies.Count == 0 && f.TrustXForwardedHeaders && f.TrustForwardedHeader && f.SendXForwardedFor && f.SendXForwardedProto && f.SendXForwardedHost && f.SendXForwardedPort, "defaults");
                    f.TrustedProxies = null!; Check.True(f.TrustedProxies != null, "null coalesced");
                }),
                C(ModelsSuite, "HealthCheckRules", "HealthCheckRules defaults and clamping", () =>
                {
                    HealthCheckRules h = new HealthCheckRules();
                    Check.True(h.ExpectedStatusCodes == null && h.BodyContains == null && h.Headers.Count == 0 && h.HostHeader == null && h.Port == 0 && h.TimeoutMs == 1000, "defaults");
                    h.Port = -1; Check.Equal(0, h.Port, "port min");
                    h.Port = 70000; Check.Equal(65535, h.Port, "port max");
                    h.TimeoutMs = 1; Check.Equal(100, h.TimeoutMs, "timeout min");
                    h.TimeoutMs = 70000; Check.Equal(60000, h.TimeoutMs, "timeout max");
                    h.Headers = null!; Check.True(h.Headers != null, "null coalesced");
                }),
                C(ModelsSuite, "OriginConnection", "OriginConnectionSettings defaults and clamping", () =>
                {
                    OriginConnectionSettings c = new OriginConnectionSettings();
                    Check.True(c.DnsRefreshSeconds == 300 && c.IdleConnectionSeconds == 90 && c.MaxConnections == 0, "defaults");
                    c.DnsRefreshSeconds = -1; c.IdleConnectionSeconds = 0; c.MaxConnections = -1;
                    Check.True(c.DnsRefreshSeconds == 0 && c.IdleConnectionSeconds == 1 && c.MaxConnections == 0, "lower");
                    c.DnsRefreshSeconds = 90000; c.IdleConnectionSeconds = 4000; c.MaxConnections = 200000;
                    Check.True(c.DnsRefreshSeconds == 86400 && c.IdleConnectionSeconds == 3600 && c.MaxConnections == 100000, "upper");
                }),
                C(ModelsSuite, "PolicySetsNullCoalesce", "EndpointPolicySet, OriginPolicySet, ApiEndpoint, and configs coalesce null policies", () =>
                {
                    foreach (IEndpointPolicies p in new IEndpointPolicies[] { new EndpointPolicySet(), new ApiEndpoint(), new ApiEndpointConfig("e") })
                    {
                        p.Hosts = null!; p.MatchConditions = null!; p.HeaderRules = null!; p.RateLimit = null!; p.Affinity = null!;
                        p.Authentication = null!; p.IpFilter = null!; p.Maintenance = null!; p.RetryPolicy = null!; p.Timeouts = null!; p.Compression = null!; p.PinningRules = null!;
                        p.Cors = null;
                        AssertEndpointDefaults(p, p.GetType().Name);
                    }
                    foreach (IOriginPolicies o in new IOriginPolicies[] { new OriginPolicySet(), new OriginServer(), new OriginServerConfig("o") })
                    {
                        o.HealthCheckRules = null!; o.Connection = null!;
                        AssertOriginDefaults(o, o.GetType().Name);
                    }
                }),
                C(ModelsSuite, "SwitchboardSettingsNew", "SwitchboardSettings v6 members default and coalesce null", () =>
                {
                    SwitchboardSettings s = new SwitchboardSettings();
                    Check.True(s.Forwarding != null && s.Forwarding.SendXForwardedFor, "forwarding default");
                    Check.True(s.Cors != null && !s.Cors.Enabled, "global cors disabled by default");
                    Check.True(s.ErrorResponses != null && s.ErrorResponses.Count == 0, "no error templates");
                    Check.True(s.AffinityCookieSecret == null, "no affinity secret");
                    s.Forwarding = null!; s.Cors = null!; s.ErrorResponses = null!;
                    Check.True(s.Forwarding != null && s.Cors != null && s.ErrorResponses != null, "null coalesced");
                }),
                C(ModelsSuite, "SwitchboardSettingsJson", "SwitchboardSettings v6 members survive JSON round trip", () =>
                {
                    SwitchboardSettings s = new SwitchboardSettings();
                    s.Forwarding.TrustedProxies.Add("10.0.0.0/8");
                    s.Forwarding.SendXForwardedPort = false;
                    s.Cors.Enabled = true;
                    s.Cors.AllowedOrigins.Add("https://a.example.com");
                    s.ErrorResponses.Add(new ErrorResponseTemplate(404, "text/plain", "nope"));
                    s.AffinityCookieSecret = "aff-secret";
                    string json = JsonSerializer.Serialize(s, PolicyCloner.JsonOptions);
                    SwitchboardSettings back = JsonSerializer.Deserialize<SwitchboardSettings>(json, PolicyCloner.JsonOptions)!;
                    Check.True(back.Forwarding.TrustedProxies.Contains("10.0.0.0/8") && !back.Forwarding.SendXForwardedPort, "forwarding");
                    Check.True(back.Cors.Enabled && back.Cors.AllowedOrigins.Contains("https://a.example.com"), "cors");
                    Check.True(back.ErrorResponses.Count == 1 && back.ErrorResponses[0].StatusCode == 404 && back.ErrorResponses[0].Body == "nope", "templates");
                    Check.Equal("aff-secret", back.AffinityCookieSecret, "secret");
                }),
                C(ModelsSuite, "AuthContextNew", "AuthContext Identity, Method, and Claims default to null and survive Base64 round trip", () =>
                {
                    AuthContext a = new AuthContext();
                    Check.True(a.Identity == null && a.Method == null && a.Claims == null, "defaults");
                    a.Identity = "alice";
                    a.Method = "Jwt";
                    a.Claims = new Dictionary<string, string> { ["sub"] = "alice", ["roles"] = "a,b" };
                    AuthContext back = AuthContext.FromBase64String(a.ToBase64String());
                    Check.True(back.Identity == "alice" && back.Method == "Jwt", "scalars");
                    Check.True(back.Claims != null && back.Claims["sub"] == "alice" && back.Claims["roles"] == "a,b", "claims");
                }),
                C(ModelsSuite, "CredentialApiKeyEndpoints", "Credential.ApiKeyEndpoints defaults empty, coalesces null, and serializes", () =>
                {
                    Credential c = new Credential(Guid.NewGuid(), "tok");
                    Check.True(c.ApiKeyEndpoints != null && c.ApiKeyEndpoints.Count == 0, "default empty");
                    c.ApiKeyEndpoints = null!;
                    Check.True(c.ApiKeyEndpoints != null, "null coalesced");
                    c.ApiKeyEndpoints = new List<string> { "ep-1", "*" };
                    string json = JsonSerializer.Serialize(c);
                    Check.Contains(json, "\"ApiKeyEndpoints\":[\"ep-1\",\"*\"]", "serialized");
                    Credential back = JsonSerializer.Deserialize<Credential>(json)!;
                    Check.Equal("ep-1|*", String.Join("|", back.ApiKeyEndpoints), "deserialized");
                }),
                C(ModelsSuite, "CredentialIsValid", "Credential.IsValid requires Active and not expired", () =>
                {
                    Credential c = new Credential(Guid.NewGuid(), "tok");
                    Check.True(c.IsValid, "active, no expiry");
                    c.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
                    Check.True(c.IsExpired && !c.IsValid, "expired");
                    c.ExpiresUtc = DateTime.UtcNow.AddMinutes(5);
                    Check.True(c.IsValid, "future expiry");
                    c.Active = false;
                    Check.False(c.IsValid, "inactive");
                }),
                C(ModelsSuite, "ApiErrorEnumNew", "New ApiErrorEnum members map to their status codes and messages and serialize as strings", () =>
                {
                    Dictionary<ApiErrorEnum, int> expected = new Dictionary<ApiErrorEnum, int>
                    {
                        [ApiErrorEnum.Forbidden] = 403,
                        [ApiErrorEnum.GatewayTimeout] = 504,
                        [ApiErrorEnum.ServiceUnavailable] = 503,
                        [ApiErrorEnum.TokenExpired] = 401,
                        [ApiErrorEnum.AuthenticationFailed] = 401,
                        [ApiErrorEnum.SlowDown] = 429,
                        [ApiErrorEnum.TooLarge] = 413,
                        [ApiErrorEnum.BadGateway] = 502,
                        [ApiErrorEnum.BadRequest] = 400,
                        [ApiErrorEnum.UnsupportedHttpVersion] = 505
                    };
                    foreach (KeyValuePair<ApiErrorEnum, int> kvp in expected)
                    {
                        ApiErrorResponse r = new ApiErrorResponse(kvp.Key);
                        Check.Equal(kvp.Value, r.StatusCode, kvp.Key + " status");
                        Check.False(r.Message.StartsWith("An unknown error code", StringComparison.Ordinal), kvp.Key + " has a specific message");
                        Check.Equal("\"" + kvp.Key + "\"", JsonSerializer.Serialize(kvp.Key), kvp.Key + " serialized");
                    }
                    foreach (ApiErrorEnum e in Enum.GetValues<ApiErrorEnum>())
                        Check.False(new ApiErrorResponse(e).Message.StartsWith("An unknown error code", StringComparison.Ordinal), e + " has a message");
                })
            };

            return new TestSuiteDescriptor(suiteId: ModelsSuite, displayName: "v6 Policy Model Defaults (unit)", cases: cases);
        }

        #endregion

        #region Schema

        /// <summary>
        /// Policy schema builder and management OpenAPI suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor SchemaSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(SchemaSuite, "PolicyTypesComplete", "PolicyTypes lists every policy model", () =>
                {
                    Type[] expected = new[]
                    {
                        typeof(HeaderRule), typeof(RateLimitPolicy), typeof(CorsPolicy), typeof(AffinityCookieSettings), typeof(AffinityPolicy),
                        typeof(StaticApiKey), typeof(ApiKeyAuthSettings), typeof(JwtAuthSettings), typeof(BasicAuthUser), typeof(BasicAuthSettings), typeof(ForwardAuthSettings), typeof(EndpointAuthenticationPolicy),
                        typeof(IpFilterPolicy), typeof(MatchCondition), typeof(MatchExpression), typeof(MaintenancePolicy), typeof(RetryPolicy), typeof(TimeoutPolicy), typeof(CompressionPolicy), typeof(CachePolicy),
                        typeof(PinningRule), typeof(HistoryPolicy), typeof(HistoryRedactionPolicy), typeof(RedactionRule), typeof(EndpointHooksPolicy), typeof(GatewayResponseModeRule), typeof(LoadBalancingKeyPolicy), typeof(StaticResponse), typeof(RedirectResponse), typeof(ResponseRuleMatch), typeof(ResponseRuleTemplate), typeof(ResponseRuleForward), typeof(ResponseRule), typeof(ErrorResponseTemplate), typeof(ForwardingSettings), typeof(HealthCheckRules), typeof(OriginConnectionSettings), typeof(OriginSrvSettings), typeof(OriginTlsSettings),
                        typeof(OpenApiEndpointMetadata), typeof(OpenApiRouteDocumentation), typeof(OpenApiParameterDocumentation), typeof(OpenApiRequestBodyDocumentation), typeof(OpenApiResponseDocumentation), typeof(OpenApiMediaTypeDocumentation)
                    };
                    Check.Equal(expected.Length, PolicySchemaBuilder.PolicyTypes.Count, "count");
                    foreach (Type t in expected) Check.True(PolicySchemaBuilder.PolicyTypes.Contains(t), "contains " + t.Name);
                }),
                C(SchemaSuite, "AddPolicySchemas", "AddPolicySchemas adds an object schema with properties for every policy type", () =>
                {
                    Dictionary<string, object> schemas = new Dictionary<string, object> { ["Existing"] = "keep" };
                    PolicySchemaBuilder.AddPolicySchemas(schemas);
                    Check.Equal("keep", schemas["Existing"], "existing schema kept");
                    foreach (Type t in PolicySchemaBuilder.PolicyTypes)
                    {
                        Dictionary<string, object> s = (Dictionary<string, object>)schemas[t.Name];
                        Check.Equal("object", s["type"], t.Name + " type");
                        Check.True(((Dictionary<string, object>)s["properties"]).Count > 0, t.Name + " has properties");
                    }
                    Check.Throws<ArgumentNullException>(() => PolicySchemaBuilder.AddPolicySchemas(null!), "null");
                }),
                C(SchemaSuite, "EveryWritablePropertyPresent", "Every serialized property of every policy type appears in its schema; read-only (computed) ones are marked readOnly", () =>
                {
                    foreach (Type t in PolicySchemaBuilder.PolicyTypes)
                    {
                        Dictionary<string, object> props = Props(PolicySchemaBuilder.BuildObjectSchema(t));
                        foreach (System.Reflection.PropertyInfo p in t.GetProperties())
                        {
                            System.Text.Json.Serialization.JsonIgnoreAttribute? ignore = (System.Text.Json.Serialization.JsonIgnoreAttribute?)Attribute.GetCustomAttribute(p, typeof(System.Text.Json.Serialization.JsonIgnoreAttribute));
                            bool ignored = ignore != null && ignore.Condition == System.Text.Json.Serialization.JsonIgnoreCondition.Always;
                            if (ignored || !p.CanRead) { Check.False(props.ContainsKey(p.Name), t.Name + "." + p.Name + " (not serialized) excluded"); continue; }
                            Check.True(props.ContainsKey(p.Name), t.Name + "." + p.Name + " present");
                            Check.Equal(!p.CanWrite, ((Dictionary<string, object>)props[p.Name]).ContainsKey("readOnly"), t.Name + "." + p.Name + " readOnly only when computed");
                        }
                    }
                }),
                C(SchemaSuite, "EnumLists", "Enum properties list their names", () =>
                {
                    Check.Equal("Request,Response", EnumOf(typeof(HeaderRule), "Phase"), "phase");
                    Check.Equal("Add,Set,Remove", EnumOf(typeof(HeaderRule), "Action"), "action");
                    Check.Equal("ClientIp,Header,Cookie,Query,RouteParameter,AuthIdentity,Global,Path", EnumOf(typeof(RateLimitPolicy), "KeySource"), "key source");
                    Check.Equal("Allow,Deny", EnumOf(typeof(IpFilterPolicy), "Mode"), "mode");
                    Check.Equal("Header,Query,Cookie,Method,Path,Host,ClientIp", EnumOf(typeof(MatchCondition), "Source"), "source");
                    Check.Equal("Equals,NotEquals,Present,Absent,Prefix,Suffix,Contains,Regex,In,Cidr", EnumOf(typeof(MatchCondition), "Operator"), "operator");
                    Check.Equal("Pool,Reject", EnumOf(typeof(PinningRule), "Fallback"), "fallback");
                    Check.Equal("string", Props(PolicySchemaBuilder.BuildObjectSchema(typeof(PinningRule)))["Fallback"] is Dictionary<string, object> d ? d["type"] : null, "enum type string");
                }),
                C(SchemaSuite, "EnumNames", "EnumNames honors EnumMember values and rejects non-enums", () =>
                {
                    Check.Equal("Pool,Reject", String.Join(",", PolicySchemaBuilder.EnumNames(typeof(PinningFallbackEnum))), "names");
                    Check.True(PolicySchemaBuilder.EnumNames(typeof(ApiErrorEnum)).Contains("GatewayTimeout"), "enum member value");
                    Check.Throws<ArgumentException>(() => PolicySchemaBuilder.EnumNames(typeof(string)), "non-enum");
                    Check.Throws<ArgumentNullException>(() => PolicySchemaBuilder.EnumNames(null!), "null");
                }),
                C(SchemaSuite, "PrimitiveTypes", "Primitive properties map to OpenAPI types", () =>
                {
                    Dictionary<string, object> rl = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(RateLimitPolicy)));
                    Check.Equal("boolean", Prop(rl, "Enabled")["type"], "bool");
                    Check.Equal("integer", Prop(rl, "PermitLimit")["type"], "int");
                    Check.Equal("int32", Prop(rl, "PermitLimit")["format"], "int32");
                    Check.Equal("string", Prop(rl, "KeyName")["type"], "string");
                    Dictionary<string, object> probe = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(SchemaProbe)));
                    Check.Equal("int64", Prop(probe, "Big")["format"], "long");
                    Check.Equal("number", Prop(probe, "Ratio")["type"], "double");
                    Check.Equal("number", Prop(probe, "Amount")["type"], "decimal");
                    Check.Equal("array", Prop(probe, "Bytes")["type"], "array");
                    Check.Equal("object", Prop(probe, "Other")["type"], "unknown object");
                    Check.Equal("integer", ((Dictionary<string, object>)Prop(probe, "Bytes")["items"])["type"], "array items");
                }),
                C(SchemaSuite, "Nullability", "Nullable reference and value types are marked nullable; non-nullable are not", () =>
                {
                    Dictionary<string, object> rl = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(RateLimitPolicy)));
                    Check.True(Prop(rl, "KeyName").ContainsKey("nullable"), "string? nullable");
                    Check.False(Prop(rl, "Enabled").ContainsKey("nullable"), "bool not nullable");
                    Check.False(Prop(rl, "KeySource").ContainsKey("nullable"), "enum not nullable");
                    Dictionary<string, object> aff = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(AffinityPolicy)));
                    Check.True(Prop(aff, "KeySource").ContainsKey("nullable") && Prop(aff, "KeySource").ContainsKey("enum"), "nullable enum");
                    Dictionary<string, object> hr = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(HeaderRule)));
                    Check.False(Prop(hr, "Name").ContainsKey("nullable"), "non-null string");
                    Check.True(Prop(hr, "Value").ContainsKey("nullable"), "nullable string");
                    Dictionary<string, object> probe = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(SchemaProbe)));
                    Check.True(Prop(probe, "Maybe").ContainsKey("nullable"), "int? nullable");
                }),
                C(SchemaSuite, "Refs", "Nested policy types use $ref; collections and dictionaries describe their items", () =>
                {
                    Dictionary<string, object> auth = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(EndpointAuthenticationPolicy)));
                    Check.Equal("#/components/schemas/ApiKeyAuthSettings", Prop(auth, "ApiKey")["$ref"], "api key ref");
                    Check.Equal("#/components/schemas/JwtAuthSettings", Prop(auth, "Jwt")["$ref"], "jwt ref");
                    Check.Equal(true, Prop(auth, "AnyBuiltInEnabled")["readOnly"], "computed property described as readOnly");
                    Dictionary<string, object> keys = Prop(Props(PolicySchemaBuilder.BuildObjectSchema(typeof(ApiKeyAuthSettings))), "Keys");
                    Check.Equal("array", keys["type"], "keys array");
                    Check.Equal("#/components/schemas/StaticApiKey", ((Dictionary<string, object>)keys["items"])["$ref"], "keys items ref");
                    Dictionary<string, object> jwt = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(JwtAuthSettings)));
                    Check.Equal("object", Prop(jwt, "RequiredClaims")["type"], "dictionary object");
                    Check.Equal("string", ((Dictionary<string, object>)Prop(jwt, "RequiredClaims")["additionalProperties"])["type"], "dictionary values");
                    Check.Equal("string", ((Dictionary<string, object>)Prop(jwt, "ValidIssuers")["items"])["type"], "list of strings");
                    Dictionary<string, object> retry = Props(PolicySchemaBuilder.BuildObjectSchema(typeof(RetryPolicy)));
                    Check.Equal("integer", ((Dictionary<string, object>)Prop(retry, "RetryOnStatusCodes")["items"])["type"], "list of ints");
                    Check.Equal("#/components/schemas/AffinityCookieSettings", Prop(Props(PolicySchemaBuilder.BuildObjectSchema(typeof(AffinityPolicy))), "Cookie")["$ref"], "cookie ref");
                }),
                C(SchemaSuite, "InterfaceEndpoint", "AddInterfaceProperties adds every IEndpointPolicies property; nullable Cors wraps its $ref", () =>
                {
                    Dictionary<string, object> props = new Dictionary<string, object>();
                    PolicySchemaBuilder.AddInterfaceProperties(props, typeof(IEndpointPolicies));
                    foreach (string name in EndpointPolicyNames) Check.True(props.ContainsKey(name), name + " present");
                    Check.Equal(EndpointPolicyNames.Length, props.Count, "no extra properties");
                    Dictionary<string, object> cors = Prop(props, "Cors");
                    Check.True(cors.ContainsKey("nullable") && cors.ContainsKey("allOf") && !cors.ContainsKey("$ref"), "nullable ref wrapped in allOf");
                    Check.Equal("#/components/schemas/CorsPolicy", ((Dictionary<string, object>)((List<object>)cors["allOf"])[0])["$ref"], "wrapped ref");
                    Check.Equal("#/components/schemas/RateLimitPolicy", Prop(props, "RateLimit")["$ref"], "non-null ref");
                    Check.Equal("#/components/schemas/HeaderRule", ((Dictionary<string, object>)Prop(props, "HeaderRules")["items"])["$ref"], "list ref");
                    Check.Equal("string", ((Dictionary<string, object>)Prop(props, "Hosts")["items"])["type"], "hosts");
                    Check.Throws<ArgumentNullException>(() => PolicySchemaBuilder.AddInterfaceProperties(null!, typeof(IEndpointPolicies)), "null props");
                    Check.Throws<ArgumentNullException>(() => PolicySchemaBuilder.AddInterfaceProperties(props, null!), "null type");
                    Check.Throws<ArgumentNullException>(() => PolicySchemaBuilder.BuildObjectSchema(null!), "null build");
                }),
                C(SchemaSuite, "InterfaceOrigin", "AddInterfaceProperties adds IOriginPolicies properties", () =>
                {
                    Dictionary<string, object> props = new Dictionary<string, object>();
                    PolicySchemaBuilder.AddInterfaceProperties(props, typeof(IOriginPolicies));
                    Check.Equal(2, props.Count, "two properties");
                    Check.Equal("#/components/schemas/HealthCheckRules", Prop(props, "HealthCheckRules")["$ref"], "health");
                    Check.Equal("#/components/schemas/OriginConnectionSettings", Prop(props, "Connection")["$ref"], "connection");
                }),
                C(SchemaSuite, "ManagementDocumentPolicySchemas", "The management OpenAPI document includes every policy schema", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument()))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        foreach (Type t in PolicySchemaBuilder.PolicyTypes)
                            Check.True(schemas.TryGetProperty(t.Name, out JsonElement s) && s.GetProperty("properties").EnumerateObject().Any(), t.Name + " schema");
                        JsonElement phase = schemas.GetProperty("HeaderRule").GetProperty("properties").GetProperty("Phase");
                        Check.Equal(2, phase.GetProperty("enum").GetArrayLength(), "enum preserved in JSON");
                    }
                }),
                C(SchemaSuite, "ManagementDocumentEndpointOriginCredential", "ApiEndpointConfig, OriginServerConfig, and Credential schemas include the v6 properties", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument()))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        JsonElement ep = schemas.GetProperty("ApiEndpointConfig").GetProperty("properties");
                        foreach (string name in EndpointPolicyNames) Check.True(ep.TryGetProperty(name, out _), "ApiEndpointConfig." + name);
                        Check.True(ep.TryGetProperty("Identifier", out _), "base properties kept");
                        Check.True(ep.GetProperty("Cors").GetProperty("nullable").GetBoolean(), "cors nullable");
                        JsonElement origin = schemas.GetProperty("OriginServerConfig").GetProperty("properties");
                        Check.True(origin.TryGetProperty("HealthCheckRules", out _) && origin.TryGetProperty("Connection", out _), "origin policies");
                        Check.True(origin.TryGetProperty("Hostname", out _), "origin base kept");
                        JsonElement cred = schemas.GetProperty("Credential").GetProperty("properties").GetProperty("ApiKeyEndpoints");
                        Check.Equal("array", cred.GetProperty("type").GetString(), "api key endpoints array");
                        Check.Equal("string", cred.GetProperty("items").GetProperty("type").GetString(), "string items");
                    }
                }),
                C(SchemaSuite, "ManagementDocumentRefsResolve", "Every $ref in the management OpenAPI document resolves to a schema", () =>
                {
                    string json = new SwitchboardOpenApiDocumentGenerator().GenerateManagementApiDocument();
                    using (JsonDocument doc = JsonDocument.Parse(json))
                    {
                        JsonElement schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");
                        List<string> refs = new List<string>();
                        CollectRefs(doc.RootElement, refs);
                        Check.True(refs.Count > 10, "refs found");
                        foreach (string r in refs.Distinct())
                        {
                            Check.True(r.StartsWith("#/components/schemas/", StringComparison.Ordinal), "local ref " + r);
                            Check.True(schemas.TryGetProperty(r.Substring("#/components/schemas/".Length), out _), "resolves " + r);
                        }
                    }
                })
            };

            return new TestSuiteDescriptor(suiteId: SchemaSuite, displayName: "v6 Policy Schemas (unit)", cases: cases);
        }

        private static readonly string[] EndpointPolicyNames = new[]
        {
            "Hosts", "MatchConditions", "Match", "HeaderRules", "RateLimit", "Cors", "Affinity", "Authentication", "IpFilter", "Maintenance", "RetryPolicy", "Timeouts", "Compression", "Cache", "PinningRules", "History", "Hooks", "LoadBalancingKey", "Action", "Respond", "Redirect", "ResponseRules", "OpenApiDocumentation"
        };

        private static Dictionary<string, object> Props(Dictionary<string, object> schema)
        {
            return (Dictionary<string, object>)schema["properties"];
        }

        private static Dictionary<string, object> Prop(Dictionary<string, object> props, string name)
        {
            Check.True(props.ContainsKey(name), "property " + name + " present");
            return (Dictionary<string, object>)props[name];
        }

        private static string EnumOf(Type t, string property)
        {
            Dictionary<string, object> p = Prop(Props(PolicySchemaBuilder.BuildObjectSchema(t)), property);
            return String.Join(",", (List<string>)p["enum"]);
        }

        private static void CollectRefs(JsonElement e, List<string> refs)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in e.EnumerateObject())
                {
                    if (p.Name == "$ref" && p.Value.ValueKind == JsonValueKind.String) refs.Add(p.Value.GetString()!);
                    else CollectRefs(p.Value, refs);
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in e.EnumerateArray()) CollectRefs(item, refs);
            }
        }

        private sealed class SchemaProbe
        {
            public long Big { get; set; } = 0;

            public double Ratio { get; set; } = 0;

            public decimal Amount { get; set; } = 0;

            public int[] Bytes { get; set; } = Array.Empty<int>();

            public Uri? Other { get; set; } = null;

            public int? Maybe { get; set; } = null;
        }

        #endregion

        #region Health-Probe

        /// <summary>
        /// Health probe evaluator suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ProbeSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(ProbeSuite, "MaxBodyBytes", "MaxBodyBytes is 1 MiB", () =>
                {
                    Check.Equal(1048576, HealthProbeEvaluator.MaxBodyBytes, "max");
                }),
                C(ProbeSuite, "DefaultStatusRange", "Without rules 200-299 is healthy and anything else is not", () =>
                {
                    foreach (int ok in new[] { 200, 204, 299 }) Check.True(HealthProbeEvaluator.Evaluate(ok, null, null, out _), ok + " healthy");
                    foreach (int bad in new[] { 100, 199, 300, 301, 404, 500, 503 })
                    {
                        Check.False(HealthProbeEvaluator.Evaluate(bad, null, null, out string? reason), bad + " unhealthy");
                        Check.Equal("HTTP " + bad, reason, bad + " reason");
                    }
                    Check.True(HealthProbeEvaluator.Evaluate(200, null, new HealthCheckRules(), out string? none), "empty rules");
                    Check.True(none == null, "no reason on success");
                }),
                C(ProbeSuite, "ExpectedStatusCodes", "ExpectedStatusCodes replaces the default range", () =>
                {
                    HealthCheckRules r = new HealthCheckRules { ExpectedStatusCodes = "200-299,301" };
                    Check.True(HealthProbeEvaluator.Evaluate(301, null, r, out _), "301 listed");
                    Check.True(HealthProbeEvaluator.Evaluate(250, null, r, out _), "range");
                    Check.False(HealthProbeEvaluator.Evaluate(302, null, r, out string? reason), "302 not listed");
                    Check.Equal("HTTP 302 not in expected status codes 200-299,301", reason, "reason");
                    HealthCheckRules only503 = new HealthCheckRules { ExpectedStatusCodes = "503" };
                    Check.True(HealthProbeEvaluator.Evaluate(503, null, only503, out _), "503 expected");
                    Check.False(HealthProbeEvaluator.Evaluate(200, null, only503, out _), "200 not expected");
                }),
                C(ProbeSuite, "InvalidExpectedFallsBack", "An unparseable ExpectedStatusCodes falls back to 2xx", () =>
                {
                    HealthCheckRules r = new HealthCheckRules { ExpectedStatusCodes = "abc" };
                    Check.True(HealthProbeEvaluator.Evaluate(200, null, r, out _), "200 healthy");
                    Check.False(HealthProbeEvaluator.Evaluate(500, null, r, out string? reason), "500 unhealthy");
                    Check.Equal("HTTP 500", reason, "plain reason");
                }),
                C(ProbeSuite, "BodyContains", "BodyContains requires the text in the body (case-sensitive)", () =>
                {
                    HealthCheckRules r = new HealthCheckRules { BodyContains = "\"status\":\"UP\"" };
                    Check.True(HealthProbeEvaluator.Evaluate(200, "{\"status\":\"UP\"}", r, out _), "contains");
                    Check.False(HealthProbeEvaluator.Evaluate(200, "{\"status\":\"up\"}", r, out string? reason), "case-sensitive");
                    Check.Equal("Response body does not contain expected text", reason, "reason");
                    Check.False(HealthProbeEvaluator.Evaluate(200, null, r, out _), "null body");
                    Check.False(HealthProbeEvaluator.Evaluate(200, "", r, out _), "empty body");
                }),
                C(ProbeSuite, "StatusCheckedFirst", "A bad status is reported before the body check", () =>
                {
                    HealthCheckRules r = new HealthCheckRules { BodyContains = "ok" };
                    Check.False(HealthProbeEvaluator.Evaluate(500, "ok", r, out string? reason), "500 unhealthy");
                    Check.Equal("HTTP 500", reason, "status reason");
                    HealthCheckRules both = new HealthCheckRules { ExpectedStatusCodes = "503", BodyContains = "maint" };
                    Check.True(HealthProbeEvaluator.Evaluate(503, "in maint mode", both, out _), "both satisfied");
                }),
                C(ProbeSuite, "NeedsBody", "NeedsBody is true only when BodyContains is set", () =>
                {
                    Check.False(HealthProbeEvaluator.NeedsBody(null), "null");
                    Check.False(HealthProbeEvaluator.NeedsBody(new HealthCheckRules()), "default");
                    Check.False(HealthProbeEvaluator.NeedsBody(new HealthCheckRules { BodyContains = "" }), "empty");
                    Check.True(HealthProbeEvaluator.NeedsBody(new HealthCheckRules { BodyContains = " " }), "whitespace counts");
                    Check.True(HealthProbeEvaluator.NeedsBody(new HealthCheckRules { BodyContains = "ok" }), "set");
                }),
                C(ProbeSuite, "FollowRedirects", "Redirects are followed unless ExpectedStatusCodes is set", () =>
                {
                    Check.True(HealthProbeEvaluator.FollowRedirects(null), "null");
                    Check.True(HealthProbeEvaluator.FollowRedirects(new HealthCheckRules()), "default");
                    Check.True(HealthProbeEvaluator.FollowRedirects(new HealthCheckRules { ExpectedStatusCodes = "  " }), "blank");
                    Check.False(HealthProbeEvaluator.FollowRedirects(new HealthCheckRules { ExpectedStatusCodes = "301" }), "set");
                }),
                C(ProbeSuite, "BuildUrlBasic", "BuildUrl composes scheme, host, origin port, and path", () =>
                {
                    Check.Equal("http://localhost:8000/health", HealthProbeEvaluator.BuildUrl(false, "localhost", 8000, "/health", null), "http");
                    Check.Equal("https://api.example.com:443/", HealthProbeEvaluator.BuildUrl(true, "api.example.com", 443, "/", null), "https");
                }),
                C(ProbeSuite, "BuildUrlPortOverride", "BuildUrl uses the rules port when non-zero", () =>
                {
                    Check.Equal("http://h:9090/x", HealthProbeEvaluator.BuildUrl(false, "h", 8000, "/x", new HealthCheckRules { Port = 9090 }), "override");
                    Check.Equal("http://h:8000/x", HealthProbeEvaluator.BuildUrl(false, "h", 8000, "/x", new HealthCheckRules { Port = 0 }), "zero keeps origin port");
                }),
                C(ProbeSuite, "BuildUrlIpv6", "BuildUrl brackets bare IPv6 literals and leaves bracketed ones alone", () =>
                {
                    Check.Equal("http://[::1]:8000/", HealthProbeEvaluator.BuildUrl(false, "::1", 8000, "/", null), "bare");
                    Check.Equal("http://[::1]:8000/", HealthProbeEvaluator.BuildUrl(false, "[::1]", 8000, "/", null), "bracketed");
                    Check.Equal("https://[2001:db8::5]:8443/h", HealthProbeEvaluator.BuildUrl(true, "2001:db8::5", 1, "h", new HealthCheckRules { Port = 8443 }), "with override");
                    Check.Equal("http://10.0.0.5:80/", HealthProbeEvaluator.BuildUrl(false, "10.0.0.5", 80, null, null), "ipv4 not bracketed");
                }),
                C(ProbeSuite, "BuildUrlPath", "BuildUrl normalizes null, empty, and relative paths and keeps query strings", () =>
                {
                    Check.Equal("http://h:1/", HealthProbeEvaluator.BuildUrl(false, "h", 1, null, null), "null");
                    Check.Equal("http://h:1/", HealthProbeEvaluator.BuildUrl(false, "h", 1, "", null), "empty");
                    Check.Equal("http://h:1/health", HealthProbeEvaluator.BuildUrl(false, "h", 1, "health", null), "relative");
                    Check.Equal("http://h:1/h?deep=1", HealthProbeEvaluator.BuildUrl(false, "h", 1, "/h?deep=1", null), "query kept");
                    Check.Throws<ArgumentNullException>(() => HealthProbeEvaluator.BuildUrl(false, null!, 1, "/", null), "null host");
                }),
                C(ProbeSuite, "StatusCodeSetParsing", "StatusCodeSet parses lists and ranges and reports errors", () =>
                {
                    Check.True(StatusCodeSet.TryParse("200-204, 301,404", out StatusCodeSet? set, out _), "parsed");
                    Check.True(set!.Contains(200) && set.Contains(204) && set.Contains(301) && set.Contains(404), "members");
                    Check.False(set.Contains(205) || set.Contains(302), "non-members");
                    Check.True(StatusCodeSet.TryParse("200,,201", out _, out _), "empty segments skipped");
                    Check.False(StatusCodeSet.TryParse(",", out _, out string? empty), "only separators");
                    Check.Equal("Status code list is empty.", empty, "empty error");
                    Check.False(StatusCodeSet.TryParse("300-200", out _, out string? backwards), "backwards");
                    Check.Contains(backwards ?? "", "ends before it starts", "backwards error");
                    Check.False(StatusCodeSet.TryParse("+200", out _, out _), "sign rejected");
                })
            };

            return new TestSuiteDescriptor(suiteId: ProbeSuite, displayName: "v6 Health Probe Evaluator (unit)", cases: cases);
        }

        #endregion

        #region Transport

        /// <summary>
        /// Upgrade tunnel helper and origin HTTP client cache suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor TransportSuiteDescriptor()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                C(TransportSuite, "IsWebSocketUpgradeTrue", "IsWebSocketUpgrade accepts GET with Upgrade: websocket and Connection: Upgrade (any case, token lists)", () =>
                {
                    Check.True(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Upgrade", "websocket", "Connection", "Upgrade")), "canonical");
                    Check.True(UpgradeTunnel.IsWebSocketUpgrade("get", PolicyTestKit.Nvc("upgrade", "WebSocket", "connection", "upgrade")), "case-insensitive");
                    Check.True(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Upgrade", "foo, websocket", "Connection", "keep-alive, Upgrade")), "token lists");
                    Check.True(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Upgrade", " websocket ", "Connection", " Upgrade ")), "padded tokens");
                }),
                C(TransportSuite, "IsWebSocketUpgradeFalse", "IsWebSocketUpgrade rejects other methods, protocols, and incomplete headers", () =>
                {
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade("POST", PolicyTestKit.Nvc("Upgrade", "websocket", "Connection", "Upgrade")), "POST");
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade(null, PolicyTestKit.Nvc("Upgrade", "websocket", "Connection", "Upgrade")), "null method");
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade("GET", null), "null headers");
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Upgrade", "websocket")), "no Connection");
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Connection", "Upgrade")), "no Upgrade");
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Upgrade", "h2c", "Connection", "Upgrade")), "h2c");
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Upgrade", "websocket", "Connection", "keep-alive")), "Connection without upgrade");
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Upgrade", "websockets", "Connection", "Upgrade")), "near miss");
                    Check.False(UpgradeTunnel.IsWebSocketUpgrade("GET", PolicyTestKit.Nvc("Upgrade", "", "Connection", "Upgrade")), "empty upgrade");
                }),
                C(TransportSuite, "BuildRequestHead", "BuildRequestHead emits an HTTP/1.1 request line, headers, and a blank line", () =>
                {
                    NameValueCollection h = new NameValueCollection();
                    h.Add("Host", "origin:8001");
                    h.Add("Upgrade", "websocket");
                    h.Add("Connection", "Upgrade");
                    string head = UpgradeTunnel.BuildRequestHead("get", "/chat?room=1", h);
                    Check.Equal("GET /chat?room=1 HTTP/1.1\r\nHost: origin:8001\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n", head, "head");
                }),
                C(TransportSuite, "BuildRequestHeadDefaults", "BuildRequestHead defaults the method to GET and the path to /", () =>
                {
                    Check.Equal("GET / HTTP/1.1\r\n\r\n", UpgradeTunnel.BuildRequestHead("", "", new NameValueCollection()), "defaults");
                    Check.Equal("GET / HTTP/1.1\r\n\r\n", UpgradeTunnel.BuildRequestHead(null!, null!, new NameValueCollection()), "nulls");
                    Check.Throws<ArgumentNullException>(() => UpgradeTunnel.BuildRequestHead("GET", "/", null!), "null headers");
                }),
                C(TransportSuite, "BuildRequestHeadMultiValue", "Multi-valued headers produce one line per value", () =>
                {
                    NameValueCollection h = new NameValueCollection();
                    h.Add("Sec-WebSocket-Protocol", "chat");
                    h.Add("Sec-WebSocket-Protocol", "superchat");
                    string head = UpgradeTunnel.BuildRequestHead("GET", "/", h);
                    Check.Equal("GET / HTTP/1.1\r\nSec-WebSocket-Protocol: chat\r\nSec-WebSocket-Protocol: superchat\r\n\r\n", head, "two lines");
                }),
                C(TransportSuite, "BuildRequestHeadSanitizes", "CR and LF are stripped from header values", () =>
                {
                    NameValueCollection h = new NameValueCollection();
                    h.Add("X-Evil", "a\r\nInjected: yes");
                    string head = UpgradeTunnel.BuildRequestHead("GET", "/", h);
                    Check.Equal("GET / HTTP/1.1\r\nX-Evil: aInjected: yes\r\n\r\n", head, "sanitized");
                }),
                C(TransportSuite, "ParseStatus", "ParseStatus extracts the status code from a response head", () =>
                {
                    Check.Equal(101, UpgradeTunnel.ParseStatus("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\n\r\n"), "101");
                    Check.Equal(404, UpgradeTunnel.ParseStatus("HTTP/1.1 404"), "no reason, no CRLF");
                    Check.Equal(200, UpgradeTunnel.ParseStatus("HTTP/1.0 200 OK"), "HTTP/1.0");
                    Check.Equal(503, UpgradeTunnel.ParseStatus("HTTP/1.1  503  Service Unavailable\r\n"), "extra spaces");
                }),
                C(TransportSuite, "ParseStatusInvalid", "ParseStatus returns 0 for invalid heads", () =>
                {
                    foreach (string? bad in new[] { null, "", "garbage", "HTTP/1.1", "HTTP/1.1 abc OK", "FOO 200 OK", "http/1.1 200 OK", "HTTP/1.1 +200 OK", "\r\nHTTP/1.1 200 OK" })
                        Check.Equal(0, UpgradeTunnel.ParseStatus(bad), "invalid: " + (bad ?? "null"));
                }),
                C(TransportSuite, "TunnelOptionsAndResultDefaults", "TunnelOptions and TunnelResult construct with sane defaults", () =>
                {
                    TunnelOptions o = new TunnelOptions();
                    TunnelResult r = new TunnelResult();
                    Check.False(r.Upgraded, "constructed");
                    Check.False(r.TimedOut, "not timed out");
                }),
                C(TransportSuite, "HandlerDefaults", "CreateHandler applies proxy-safe defaults", () =>
                {
                    using (SocketsHttpHandler h = OriginHttpClientCache.CreateHandler(new OriginConnectionSettings(), 0))
                    {
                        Check.False(h.AllowAutoRedirect, "no auto redirect");
                        Check.False(h.UseCookies, "no cookies");
                        Check.Equal(DecompressionMethods.None, h.AutomaticDecompression, "no decompression");
                        Check.Equal(TimeSpan.FromSeconds(300), h.PooledConnectionLifetime, "lifetime from DnsRefreshSeconds");
                        Check.Equal(TimeSpan.FromSeconds(90), h.PooledConnectionIdleTimeout, "idle timeout");
                        Check.Equal(Int32.MaxValue, h.MaxConnectionsPerServer, "unlimited connections");
                        Check.Equal(Timeout.InfiniteTimeSpan, h.ConnectTimeout, "no connect timeout");
                        Check.Equal(TimeSpan.Zero, h.Expect100ContinueTimeout, "no expect-continue delay");
                    }
                }),
                C(TransportSuite, "HandlerCustom", "CreateHandler maps every connection setting", () =>
                {
                    OriginConnectionSettings s = new OriginConnectionSettings { DnsRefreshSeconds = 0, IdleConnectionSeconds = 15, MaxConnections = 8 };
                    using (SocketsHttpHandler h = OriginHttpClientCache.CreateHandler(s, 2500))
                    {
                        Check.Equal(Timeout.InfiniteTimeSpan, h.PooledConnectionLifetime, "zero DNS refresh -> infinite lifetime");
                        Check.Equal(TimeSpan.FromSeconds(15), h.PooledConnectionIdleTimeout, "idle");
                        Check.Equal(8, h.MaxConnectionsPerServer, "max connections");
                        Check.Equal(TimeSpan.FromMilliseconds(2500), h.ConnectTimeout, "connect timeout");
                    }
                    using (SocketsHttpHandler h = OriginHttpClientCache.CreateHandler(new OriginConnectionSettings { DnsRefreshSeconds = 45 }, -5))
                    {
                        Check.Equal(TimeSpan.FromSeconds(45), h.PooledConnectionLifetime, "lifetime");
                        Check.Equal(Timeout.InfiniteTimeSpan, h.ConnectTimeout, "negative connect timeout -> infinite");
                    }
                    Check.Throws<ArgumentNullException>(() => OriginHttpClientCache.CreateHandler(null!, 0), "null settings");
                }),
                C(TransportSuite, "CacheReuse", "Get returns the same client for the same origin and settings", () =>
                {
                    using (OriginHttpClientCache cache = new OriginHttpClientCache())
                    {
                        OriginServer o = new OriginServer { Identifier = "o1" };
                        HttpClient a = cache.Get(o, 1000);
                        HttpClient b = cache.Get(o, 1000);
                        Check.True(ReferenceEquals(a, b), "same instance");
                        Check.Equal(1, cache.Count, "one entry");
                        Check.Equal(Timeout.InfiniteTimeSpan, a.Timeout, "client timeout infinite (policies enforce timeouts)");
                    }
                }),
                C(TransportSuite, "CacheKeyedBySettings", "Get creates new clients when the origin, connection settings, or connect timeout differ", () =>
                {
                    using (OriginHttpClientCache cache = new OriginHttpClientCache())
                    {
                        OriginServer o1 = new OriginServer { Identifier = "o1" };
                        OriginServer o2 = new OriginServer { Identifier = "o2" };
                        HttpClient a = cache.Get(o1, 0);
                        Check.False(ReferenceEquals(a, cache.Get(o2, 0)), "different origin");
                        Check.False(ReferenceEquals(a, cache.Get(o1, 500)), "different connect timeout");
                        Check.True(ReferenceEquals(a, cache.Get(o1, -1)), "negative timeout equals zero");
                        o1.Connection.MaxConnections = 4;
                        HttpClient c = cache.Get(o1, 0);
                        Check.False(ReferenceEquals(a, c), "max connections changed");
                        o1.Connection.IdleConnectionSeconds = 5;
                        Check.False(ReferenceEquals(c, cache.Get(o1, 0)), "idle changed");
                        o1.Connection.DnsRefreshSeconds = 10;
                        Check.Equal(5, cache.Count, "entries before DNS change");
                        cache.Get(o1, 0);
                        Check.Equal(6, cache.Count, "dns refresh changed creates another entry");
                    }
                }),
                C(TransportSuite, "CachePrune", "Prune removes clients whose origin is no longer live", () =>
                {
                    using (OriginHttpClientCache cache = new OriginHttpClientCache())
                    {
                        cache.Get(new OriginServer { Identifier = "keep" }, 0);
                        cache.Get(new OriginServer { Identifier = "drop" }, 0);
                        cache.Get(new OriginServer { Identifier = "drop" }, 100);
                        cache.Prune(new List<string> { "keep" });
                        Check.Equal(1, cache.Count, "only kept origin remains");
                        cache.Prune(null);
                        Check.Equal(0, cache.Count, "null prunes all");
                    }
                }),
                C(TransportSuite, "CacheDisposed", "Get throws after Dispose and rejects a null origin", () =>
                {
                    OriginHttpClientCache cache = new OriginHttpClientCache();
                    Check.Throws<ArgumentNullException>(() => cache.Get(null!, 0), "null origin");
                    cache.Get(new OriginServer { Identifier = "o" }, 0);
                    cache.Dispose();
                    Check.Equal(0, cache.Count, "cleared");
                    Check.Throws<ObjectDisposedException>(() => cache.Get(new OriginServer { Identifier = "o" }, 0), "disposed");
                    cache.Dispose();
                })
            };

            return new TestSuiteDescriptor(suiteId: TransportSuite, displayName: "v6 Transport Helpers (unit)", cases: cases);
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor C(string suite, string id, string name, Action body)
        {
            return PolicyTestKit.Case(suite, id, name, body);
        }

        #endregion
    }
}
